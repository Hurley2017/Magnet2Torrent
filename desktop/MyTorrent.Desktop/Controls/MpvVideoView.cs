using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using MyTorrent.Desktop.Platform;
using MyTorrent.UI.ViewModels;

namespace MyTorrent.Desktop.Controls;

public readonly record struct MpvPlaybackSnapshot(
    bool IsPlaying,
    bool IsPaused,
    bool IsPausedForCache,
    bool IsSeeking,
    bool IsEofReached,
    bool IsCoreIdle,
    double PositionSec,
    double DurationSec,
    double CacheEndSec,
    int CacheBufferingPercent,
    int TrackCount);

/// <summary>
/// Zero-copy GPU-composited libmpv video surface rendered directly into Avalonia's
/// OpenGL framebuffer via OpenGlControlBase.
/// Renders inside ONE window across macOS, Windows, and Linux (including Wayland) with
/// hardware decoding (VideoToolbox / D3D11VA / VAAPI), HDR tone-mapping, crisp libass
/// subtitles, and floating Avalonia HUD overlays with zero airspace or stretch issues.
/// </summary>
public sealed unsafe class MpvVideoView : OpenGlControlBase, IDisposable
{
    private const int GlColorBufferBit = 0x00004000;

    private readonly object _sync = new();
    private IntPtr _mpv = IntPtr.Zero;
    private IntPtr _renderCtx = IntPtr.Zero;
    private GlInterface? _gl;
    private bool _glInitialized;
    private bool _disposed;
    private bool _terminateRequested;
    private int _renderPending;
    private string? _pendingMediaUri;
    private double _pendingStartSeconds;

    // Rooted native delegates so GC never collects them while libmpv holds function pointers
    private MpvGetProcAddressDelegate? _getProcAddressDelegate;
    private MpvRenderUpdateCallbackDelegate? _renderUpdateDelegate;
    private IntPtr _macOpenGlFramework = IntPtr.Zero;

    public bool IsMpvInitialized => _mpv != IntPtr.Zero;
    public string? LastEndFileError { get; private set; }

    public void EnsureInitialized(bool hardwareDecoding, string? preferredAudioLang = null, string? preferredSubLang = null)
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (_mpv != IntPtr.Zero) return;

            MpvBootstrap.Initialize();

            var mpv = MpvNative.mpv_create();
            if (mpv == IntPtr.Zero)
                throw new InvalidOperationException("mpv_create() returned null.");

            try
            {
                // Mandatory for OpenGL render-context embedding (prevents spawning a separate OS window)
                SetOption(mpv, "vo", "libmpv");
                // Use zero-copy VideoToolbox on macOS; use copy-back hwdec on Windows/Linux so WGL/ANGLE/OpenGL
                // frame presentation never stalls on D3D11<->OpenGL interop or skips frames.
                var hwdecMode = !hardwareDecoding
                    ? "no"
                    : OperatingSystem.IsMacOS() ? "auto-safe" : "auto-copy";
                SetOption(mpv, "hwdec", hwdecMode);
                SetOption(mpv, "keep-open", "yes");
                SetOption(mpv, "idle", "yes");
                SetOption(mpv, "osc", "no");
                SetOption(mpv, "osd-level", "0");
                SetOption(mpv, "input-default-bindings", "no");
                SetOption(mpv, "input-vo-keyboard", "no");
                SetOption(mpv, "terminal", "no");
                SetOption(mpv, "volume-max", "150");
                SetOption(mpv, "cache", "yes");
                SetOption(mpv, "cache-pause-initial", "yes");
                SetOption(mpv, "cache-pause-wait", "2");
                SetOption(mpv, "demuxer-readahead-secs", "30");
                SetOption(mpv, "demuxer-max-bytes", "150MiB");
                SetOption(mpv, "demuxer-max-back-bytes", "32MiB");
                SetOption(mpv, "demuxer-mkv-probe-start-time", "no");
                SetOption(mpv, "video-sync", "audio");
                SetOption(mpv, "stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_delay_max=5");
                SetOption(mpv, "tone-mapping", "bt.2446a");
                SetOption(mpv, "sub-auto", "fuzzy");
                SetOption(mpv, "sub-font-size", "44");

                if (!string.IsNullOrWhiteSpace(preferredAudioLang))
                    SetOption(mpv, "alang", preferredAudioLang.Trim());
                if (!string.IsNullOrWhiteSpace(preferredSubLang))
                    SetOption(mpv, "slang", preferredSubLang.Trim());

                var rc = MpvNative.mpv_initialize(mpv);
                if (rc < 0)
                    throw new InvalidOperationException($"mpv_initialize failed: {MpvNative.GetErrorMessage(rc)}");

                _mpv = mpv;
            }
            catch
            {
                MpvNative.mpv_terminate_destroy(mpv);
                throw;
            }
        }

        if (_glInitialized)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed) RequestNextFrameRendering();
            }, DispatcherPriority.Render);
        }
    }

    public void LoadMedia(string uriOrPath, double startSeconds = 0)
    {
        var needRenderKick = false;
        var effectiveStart = startSeconds >= 2.5 ? startSeconds : 0;
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            LastEndFileError = null;
            if (_renderCtx == IntPtr.Zero)
            {
                // Defer loadfile until OnOpenGlRender creates the render context; calling loadfile
                // before _renderCtx is set causes vo=libmpv to abort immediately ("No render context set").
                _pendingMediaUri = uriOrPath;
                _pendingStartSeconds = effectiveStart;
                needRenderKick = _glInitialized;
            }
            else
            {
                _pendingMediaUri = null;
                _pendingStartSeconds = 0;
                MpvNative.mpv_set_property_string(
                    _mpv,
                    "start",
                    effectiveStart > 0 ? effectiveStart.ToString("0.###", CultureInfo.InvariantCulture) : "none");
                MpvNative.SetPropertyFlag(_mpv, "pause", false);
                MpvNative.CommandAsync(_mpv, "loadfile", uriOrPath, "replace");
                needRenderKick = true;
            }
        }

        if (needRenderKick)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed) RequestNextFrameRendering();
            }, DispatcherPriority.Render);
        }
    }

    public void StopPlayback()
    {
        lock (_sync)
        {
            _pendingMediaUri = null;
            if (_mpv == IntPtr.Zero) return;
            MpvNative.CommandAsync(_mpv, "stop");
        }
    }

    public void SetPaused(bool paused)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            MpvNative.SetPropertyFlag(_mpv, "pause", paused);
        }
    }

    public void SeekAbsoluteSeconds(double targetSeconds)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            var sec = Math.Max(0, targetSeconds).ToString("0.###", CultureInfo.InvariantCulture);
            MpvNative.CommandAsync(_mpv, "seek", sec, "absolute");
        }
    }

    public void SetVolume(int volume, bool muted)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            MpvNative.SetPropertyFlag(_mpv, "mute", muted);
            MpvNative.SetPropertyDouble(_mpv, "volume", Math.Clamp(volume, 0, 150));
        }
    }

    public void SetSpeed(float rate)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            MpvNative.SetPropertyDouble(_mpv, "speed", Math.Clamp(rate, 0.25, 4.0));
        }
    }

    /// <summary>
    /// Maps PlayerViewModel's 0.5..1.5 brightness scale (1.0 = neutral) to libmpv's -100..100 GPU shader brightness.
    /// </summary>
    public void SetBrightness(float normalizedValue)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            var mpvBrightness = Math.Clamp((long)Math.Round((normalizedValue - 1.0f) * 100f), -100, 100);
            MpvNative.SetPropertyInt64(_mpv, "brightness", mpvBrightness);
        }
    }

    public void SetAudioTrack(int trackId)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            MpvNative.mpv_set_property_string(_mpv, "aid", trackId <= 0 ? "no" : trackId.ToString(CultureInfo.InvariantCulture));
        }
    }

    public void SetSubtitleTrack(int trackId)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            MpvNative.mpv_set_property_string(_mpv, "sid", trackId <= 0 ? "no" : trackId.ToString(CultureInfo.InvariantCulture));
        }
    }

    public void AddExternalSubtitle(string filePath, bool select = true)
    {
        lock (_sync)
        {
            if (_mpv == IntPtr.Zero) return;
            MpvNative.CommandAsync(_mpv, "sub-add", filePath, select ? "select" : "auto");
        }
    }

    public (List<TrackOption> Audio, int ActiveAudioId, List<TrackOption> Subtitles, int ActiveSubtitleId) GetTracks()
    {
        var audio = new List<TrackOption>();
        var subs = new List<TrackOption> { new(-1, "Disabled") };
        var activeAid = -1;
        var activeSid = -1;

        lock (_sync)
        {
            if (_mpv == IntPtr.Zero)
                return (audio, activeAid, subs, activeSid);

            if (!MpvNative.TryGetPropertyInt64(_mpv, "track-list/count", out var count) || count <= 0)
                return (audio, activeAid, subs, activeSid);

            for (var i = 0; i < count; i++)
            {
                var type = MpvNative.GetPropertyString(_mpv, $"track-list/{i}/type");
                if (type is not ("audio" or "sub"))
                    continue;

                if (!MpvNative.TryGetPropertyInt64(_mpv, $"track-list/{i}/id", out var idLong))
                    continue;

                var id = (int)idLong;
                var title = MpvNative.GetPropertyString(_mpv, $"track-list/{i}/title");
                var lang = MpvNative.GetPropertyString(_mpv, $"track-list/{i}/lang");
                MpvNative.TryGetPropertyFlag(_mpv, $"track-list/{i}/selected", out var selected);

                var label = BuildTrackLabel(id, title, lang);
                if (type == "audio")
                {
                    audio.Add(new TrackOption(id, label));
                    if (selected) activeAid = id;
                }
                else
                {
                    subs.Add(new TrackOption(id, label));
                    if (selected) activeSid = id;
                }
            }
        }

        return (audio, activeAid, subs, activeSid);
    }

    public MpvPlaybackSnapshot PollStateAndDrainEvents(out bool fileLoadedEvent, out bool endFileEvent)
    {
        fileLoadedEvent = false;
        endFileEvent = false;

        lock (_sync)
        {
            if (_mpv == IntPtr.Zero)
                return default;

            // Drain mpv's event queue so it never backs up
            for (var i = 0; i < 64; i++)
            {
                var evPtr = MpvNative.mpv_wait_event(_mpv, 0);
                if (evPtr == IntPtr.Zero) break;
                var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
                if (ev.EventId == MpvEventId.None) break;
                if (ev.EventId == MpvEventId.FileLoaded) fileLoadedEvent = true;
                if (ev.EventId == MpvEventId.EndFile)
                {
                    endFileEvent = true;
                    if (ev.Data != IntPtr.Zero)
                    {
                        var reason = Marshal.ReadInt32(ev.Data, 0);
                        var error = Marshal.ReadInt32(ev.Data, 4);
                        if (reason == 4) // MPV_END_FILE_REASON_ERROR
                            LastEndFileError = error != 0 ? MpvNative.GetErrorMessage(error) : "Playback error";
                    }
                }
            }

            MpvNative.TryGetPropertyFlag(_mpv, "pause", out var paused);
            MpvNative.TryGetPropertyFlag(_mpv, "paused-for-cache", out var pausedForCache);
            MpvNative.TryGetPropertyFlag(_mpv, "seeking", out var seeking);
            MpvNative.TryGetPropertyFlag(_mpv, "eof-reached", out var eofReached);
            MpvNative.TryGetPropertyFlag(_mpv, "core-idle", out var coreIdle);
            MpvNative.TryGetPropertyDouble(_mpv, "time-pos", out var posSec);
            MpvNative.TryGetPropertyDouble(_mpv, "duration", out var durSec);
            MpvNative.TryGetPropertyDouble(_mpv, "demuxer-cache-time", out var cacheEndSec);
            MpvNative.TryGetPropertyInt64(_mpv, "cache-buffering-state", out var cachePct);
            MpvNative.TryGetPropertyInt64(_mpv, "track-list/count", out var trackCount);

            var isPlaying = !paused && !eofReached && (!coreIdle || durSec > 0);
            return new MpvPlaybackSnapshot(
                IsPlaying: isPlaying,
                IsPaused: paused,
                IsPausedForCache: pausedForCache,
                IsSeeking: seeking,
                IsEofReached: eofReached,
                IsCoreIdle: coreIdle,
                PositionSec: Math.Max(0, posSec),
                DurationSec: Math.Max(0, durSec),
                CacheEndSec: Math.Max(0, cacheEndSec),
                CacheBufferingPercent: (int)Math.Clamp(cachePct, 0, 100),
                TrackCount: (int)Math.Max(0, trackCount));
        }
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);
        lock (_sync)
        {
            _gl = gl;
            _glInitialized = true;
            if (_mpv != IntPtr.Zero && _renderCtx == IntPtr.Zero && !_disposed)
                CreateRenderContextLocked(gl);
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        IntPtr renderCtx;
        lock (_sync)
        {
            _gl = gl;
            if (!_disposed && _mpv != IntPtr.Zero && _renderCtx == IntPtr.Zero)
                CreateRenderContextLocked(gl);

            renderCtx = _renderCtx;
        }

        if (renderCtx == IntPtr.Zero || _disposed)
        {
            gl.ClearColor(0f, 0f, 0f, 1f);
            gl.Clear(GlColorBufferBit);
            return;
        }

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var pixelWidth = Math.Max(1, (int)Math.Round(Bounds.Width * scaling));
        var pixelHeight = Math.Max(1, (int)Math.Round(Bounds.Height * scaling));

        var fbo = new MpvOpenGlFbo
        {
            Fbo = fb,
            W = pixelWidth,
            H = pixelHeight,
            InternalFormat = 0
        };
        int flipY = 1;
        int blockForTargetTime = 0;

        var renderParams = stackalloc MpvRenderParam[4];
        renderParams[0] = new MpvRenderParam { Type = MpvRenderParamType.OpenGlFbo, Data = (IntPtr)(&fbo) };
        renderParams[1] = new MpvRenderParam { Type = MpvRenderParamType.FlipY, Data = (IntPtr)(&flipY) };
        renderParams[2] = new MpvRenderParam { Type = MpvRenderParamType.BlockForTargetTime, Data = (IntPtr)(&blockForTargetTime) };
        renderParams[3] = new MpvRenderParam { Type = MpvRenderParamType.Invalid, Data = IntPtr.Zero };

        _ = MpvNative.mpv_render_context_update(renderCtx);
        MpvNative.mpv_render_context_render(renderCtx, renderParams);
        MpvNative.mpv_render_context_report_swap(renderCtx);
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        FreeRenderContextOnGlThread();
        base.OnOpenGlDeinit(gl);
    }

    protected override void OnOpenGlLost()
    {
        FreeRenderContextOnGlThread();
        base.OnOpenGlLost();
    }

    private void CreateRenderContextLocked(GlInterface gl)
    {
        if (_mpv == IntPtr.Zero || _renderCtx != IntPtr.Zero) return;

        _getProcAddressDelegate = (_, namePtr) => ResolveGlProcAddress(gl, namePtr);
        _renderUpdateDelegate = _ => OnMpvRenderUpdate();

        var apiTypeBytes = Encoding.UTF8.GetBytes("opengl\0");
        fixed (byte* apiTypePtr = apiTypeBytes)
        {
            var glInitParams = new MpvOpenGlInitParams
            {
                GetProcAddress = Marshal.GetFunctionPointerForDelegate(_getProcAddressDelegate),
                GetProcAddressCtx = IntPtr.Zero,
                ExtraExts = IntPtr.Zero
            };

            var createParams = stackalloc MpvRenderParam[3];
            createParams[0] = new MpvRenderParam { Type = MpvRenderParamType.ApiType, Data = (IntPtr)apiTypePtr };
            createParams[1] = new MpvRenderParam { Type = MpvRenderParamType.OpenGlInitParams, Data = (IntPtr)(&glInitParams) };
            createParams[2] = new MpvRenderParam { Type = MpvRenderParamType.Invalid, Data = IntPtr.Zero };

            var rc = MpvNative.mpv_render_context_create(out var ctx, _mpv, createParams);
            if (rc < 0 || ctx == IntPtr.Zero)
                throw new InvalidOperationException($"mpv_render_context_create failed: {MpvNative.GetErrorMessage(rc)}");

            _renderCtx = ctx;
            MpvNative.mpv_render_context_set_update_callback(
                _renderCtx,
                Marshal.GetFunctionPointerForDelegate(_renderUpdateDelegate),
                IntPtr.Zero);

            if (!string.IsNullOrEmpty(_pendingMediaUri))
            {
                var queuedUri = _pendingMediaUri;
                var queuedStart = _pendingStartSeconds;
                _pendingMediaUri = null;
                _pendingStartSeconds = 0;
                MpvNative.mpv_set_property_string(
                    _mpv,
                    "start",
                    queuedStart > 0 ? queuedStart.ToString("0.###", CultureInfo.InvariantCulture) : "none");
                MpvNative.SetPropertyFlag(_mpv, "pause", false);
                MpvNative.CommandAsync(_mpv, "loadfile", queuedUri, "replace");
            }
        }
    }

    private IntPtr ResolveGlProcAddress(GlInterface gl, IntPtr nameUtf8)
    {
        if (nameUtf8 == IntPtr.Zero) return IntPtr.Zero;
        var name = Marshal.PtrToStringUTF8(nameUtf8);
        if (string.IsNullOrEmpty(name)) return IntPtr.Zero;

        var addr = gl.GetProcAddress(name);
        if (addr != IntPtr.Zero)
            return addr;

        if (OperatingSystem.IsMacOS())
        {
            addr = MpvBootstrap.dlsym_mac(MpvBootstrap.MacRtldDefault, name);
            if (addr != IntPtr.Zero)
                return addr;

            if (_macOpenGlFramework == IntPtr.Zero)
            {
                NativeLibrary.TryLoad(
                    "/System/Library/Frameworks/OpenGL.framework/OpenGL",
                    out _macOpenGlFramework);
            }
            if (_macOpenGlFramework != IntPtr.Zero &&
                NativeLibrary.TryGetExport(_macOpenGlFramework, name, out var fwAddr))
            {
                return fwAddr;
            }
        }

        return IntPtr.Zero;
    }

    private void OnMpvRenderUpdate()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _renderPending, 1) != 0)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _renderPending, 0);
            if (_disposed) return;
            if (_renderCtx != IntPtr.Zero)
                RequestNextFrameRendering();
        }, DispatcherPriority.Render);
    }

    private void FreeRenderContextOnGlThread()
    {
        IntPtr ctxToFree;
        IntPtr mpvToDestroy = IntPtr.Zero;
        lock (_sync)
        {
            _glInitialized = false;
            _gl = null;
            ctxToFree = _renderCtx;
            _renderCtx = IntPtr.Zero;
            if (_terminateRequested && _mpv != IntPtr.Zero)
            {
                mpvToDestroy = _mpv;
                _mpv = IntPtr.Zero;
            }
        }

        if (ctxToFree != IntPtr.Zero)
        {
            try
            {
                MpvNative.mpv_render_context_set_update_callback(ctxToFree, IntPtr.Zero, IntPtr.Zero);
                MpvNative.mpv_render_context_free(ctxToFree);
            }
            catch { }
        }

        if (mpvToDestroy != IntPtr.Zero)
        {
            try { MpvNative.mpv_terminate_destroy(mpvToDestroy); } catch { }
        }
    }

    public void RequestShutdown()
    {
        lock (_sync)
        {
            _disposed = true;
            _terminateRequested = true;
            _pendingMediaUri = null;
            if (_renderCtx != IntPtr.Zero)
            {
                try { MpvNative.mpv_render_context_set_update_callback(_renderCtx, IntPtr.Zero, IntPtr.Zero); } catch { }
            }
            if (_mpv != IntPtr.Zero)
            {
                try { MpvNative.CommandAsync(_mpv, "stop"); } catch { }
            }
        }
    }

    public void Dispose()
    {
        IntPtr ctxToFree = IntPtr.Zero;
        IntPtr mpvToDestroy = IntPtr.Zero;

        lock (_sync)
        {
            _disposed = true;
            _terminateRequested = true;
            _pendingMediaUri = null;
            if (_renderCtx != IntPtr.Zero)
            {
                ctxToFree = _renderCtx;
                _renderCtx = IntPtr.Zero;
            }
            if (_mpv != IntPtr.Zero)
            {
                mpvToDestroy = _mpv;
                _mpv = IntPtr.Zero;
            }
        }

        if (ctxToFree != IntPtr.Zero)
        {
            try
            {
                MpvNative.mpv_render_context_set_update_callback(ctxToFree, IntPtr.Zero, IntPtr.Zero);
                MpvNative.mpv_render_context_free(ctxToFree);
            }
            catch { }
        }

        if (mpvToDestroy != IntPtr.Zero)
        {
            try { MpvNative.mpv_terminate_destroy(mpvToDestroy); } catch { }
        }
    }

    private static void SetOption(IntPtr mpv, string name, string value)
    {
        _ = MpvNative.mpv_set_option_string(mpv, name, value);
    }

    private static string BuildTrackLabel(int id, string? title, string? lang)
    {
        var hasTitle = !string.IsNullOrWhiteSpace(title);
        var hasLang = !string.IsNullOrWhiteSpace(lang);
        if (hasTitle && hasLang) return $"{title} ({lang!.ToUpperInvariant()})";
        if (hasTitle) return title!;
        if (hasLang) return $"Track {id} ({lang!.ToUpperInvariant()})";
        return $"Track {id}";
    }
}
