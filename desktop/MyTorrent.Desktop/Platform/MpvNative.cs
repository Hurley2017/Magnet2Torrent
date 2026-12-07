using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace MyTorrent.Desktop.Platform;

/// <summary>
/// Cross-platform native libmpv resolver, C-locale initializer, and P/Invoke surface
/// (libmpv client API v2 + OpenGL render context API).
/// </summary>
public static class MpvBootstrap
{
    private static readonly object Sync = new();
    private static bool _initialized;
    private static IntPtr _loadedHandle = IntPtr.Zero;

    public static string? LoadedLibraryPath { get; private set; }

    public static void Initialize()
    {
        lock (Sync)
        {
            if (_initialized) return;

            EnsureNumericCLocale();
            NativeLibrary.SetDllImportResolver(typeof(MpvNative).Assembly, ResolveLibMpv);
            _loadedHandle = LoadNativeLibMpv();
            _initialized = true;
        }
    }

    public static bool TryInitialize(out string? error)
    {
        try
        {
            Initialize();
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static IntPtr ResolveLibMpv(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, MpvNative.LibName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        lock (Sync)
        {
            if (_loadedHandle != IntPtr.Zero)
                return _loadedHandle;

            _loadedHandle = LoadNativeLibMpv();
            return _loadedHandle;
        }
    }

    private static IntPtr LoadNativeLibMpv()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>();

        if (OperatingSystem.IsMacOS())
        {
            var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
            candidates.Add(Path.Combine(baseDir, "libmpv", rid, "libmpv.dylib"));
            candidates.Add(Path.Combine(baseDir, "libmpv", rid, "libmpv.2.dylib"));
            candidates.Add(Path.Combine(baseDir, "libmpv", "libmpv.dylib"));
            candidates.Add(Path.Combine(baseDir, "libmpv.dylib"));
            candidates.Add(Path.Combine(baseDir, "libmpv.2.dylib"));
            candidates.Add("/opt/homebrew/lib/libmpv.2.dylib");
            candidates.Add("/opt/homebrew/lib/libmpv.dylib");
            candidates.Add("/usr/local/lib/libmpv.2.dylib");
            candidates.Add("/usr/local/lib/libmpv.dylib");
            candidates.Add("libmpv.2.dylib");
            candidates.Add("libmpv.dylib");
        }
        else if (OperatingSystem.IsWindows())
        {
            candidates.Add(Path.Combine(baseDir, "libmpv", "win-x64", "libmpv-2.dll"));
            candidates.Add(Path.Combine(baseDir, "libmpv", "libmpv-2.dll"));
            candidates.Add(Path.Combine(baseDir, "libmpv-2.dll"));
            candidates.Add(Path.Combine(baseDir, "mpv-2.dll"));
            candidates.Add("libmpv-2.dll");
            candidates.Add("mpv-2.dll");
            candidates.Add("mpv.dll");
        }
        else
        {
            candidates.Add(Path.Combine(baseDir, "libmpv", "linux-x64", "libmpv.so.2"));
            candidates.Add(Path.Combine(baseDir, "libmpv", "linux-x64", "libmpv.so.1"));
            candidates.Add(Path.Combine(baseDir, "libmpv.so.2"));
            candidates.Add(Path.Combine(baseDir, "libmpv.so.1"));
            candidates.Add("libmpv.so.2");
            candidates.Add("libmpv.so.1");
            candidates.Add("libmpv.so");
        }

        string? lastError = null;
        foreach (var path in candidates)
        {
            if (Path.IsPathRooted(path) && !File.Exists(path))
                continue;

            try
            {
                if (OperatingSystem.IsMacOS() && Path.IsPathRooted(path))
                {
                    var handle = TryLoadMacBundled(path);
                    if (handle != IntPtr.Zero)
                    {
                        LoadedLibraryPath = path;
                        return handle;
                    }
                }

                if (NativeLibrary.TryLoad(path, out var libHandle))
                {
                    LoadedLibraryPath = path;
                    return libHandle;
                }
            }
            catch (Exception ex)
            {
                lastError = $"{path}: {ex.Message}";
            }
        }

        var installHint = OperatingSystem.IsMacOS()
            ? "Run './desktop/scripts/fetch-libmpv.sh' or 'brew install mpv'."
            : OperatingSystem.IsWindows()
                ? "Run '.\\desktop\\scripts\\fetch-libmpv.ps1' to download libmpv-2.dll."
                : "Install libmpv via your package manager (e.g. 'sudo apt install libmpv2').";

        throw new DllNotFoundException(
            $"Unable to load native libmpv runtime. {installHint}" +
            (string.IsNullOrWhiteSpace(lastError) ? "" : $" Last error: {lastError}"));
    }

    private static IntPtr TryLoadMacBundled(string mpvDylibPath)
    {
        // Try normal load first (succeeds directly when @loader_path rpath is present)
        if (NativeLibrary.TryLoad(mpvDylibPath, out var direct))
            return direct;

        // Fallback: preload sibling dylibs globally in dependency order so @rpath resolves
        var dir = Path.GetDirectoryName(mpvDylibPath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            const int rtldNowGlobal = 0x2 | 0x8;
            foreach (var dylib in Directory.EnumerateFiles(dir, "*.dylib"))
            {
                if (string.Equals(dylib, mpvDylibPath, StringComparison.Ordinal))
                    continue;
                _ = dlopen(dylib, rtldNowGlobal);
            }
            return dlopen(mpvDylibPath, rtldNowGlobal);
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// libmpv requires LC_NUMERIC="C" on POSIX systems or mpv_initialize() fails with MPV_ERROR_UNSUPPORTED.
    /// </summary>
    private static void EnsureNumericCLocale()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                // macOS <locale.h>: LC_NUMERIC = 4
                _ = setlocale_mac(4, "C");
            }
            else if (OperatingSystem.IsLinux())
            {
                // Linux glibc <locale.h>: LC_NUMERIC = 1
                _ = setlocale_linux(1, "C");
            }
        }
        catch
        {
            // Non-fatal fallback
        }
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "setlocale", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr setlocale_mac(int category, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale);

    [DllImport("libc", EntryPoint = "setlocale", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr setlocale_linux(int category, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dlopen", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr dlopen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dlsym", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr dlsym_mac(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string symbol);

    internal static readonly IntPtr MacRtldDefault = new(-2);
}

internal enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5
}

internal enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    PlaybackRestart = 21
}

internal enum MpvRenderParamType
{
    Invalid = 0,
    ApiType = 1,
    OpenGlInitParams = 2,
    OpenGlFbo = 3,
    FlipY = 4,
    Depth = 5,
    IccProfile = 6,
    AmbientLight = 7,
    X11Display = 8,
    WlDisplay = 9,
    AdvancedControl = 10,
    NextFrameInfo = 11,
    BlockForTargetTime = 12,
    SkipRendering = 13
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserData;
    public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvRenderParam
{
    public MpvRenderParamType Type;
    public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvOpenGlInitParams
{
    public IntPtr GetProcAddress;
    public IntPtr GetProcAddressCtx;
    public IntPtr ExtraExts;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvOpenGlFbo
{
    public int Fbo;
    public int W;
    public int H;
    public int InternalFormat;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate IntPtr MpvGetProcAddressDelegate(IntPtr ctx, IntPtr nameUtf8);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void MpvRenderUpdateCallbackDelegate(IntPtr cbCtx);

internal static unsafe class MpvNative
{
    public const string LibName = "mpv";

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong mpv_client_api_version();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_error_string(int error);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_create();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(IntPtr ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        void* data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_get_property_string(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        void* data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_free(IntPtr data);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command(IntPtr ctx, IntPtr[] args);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command_async(IntPtr ctx, ulong replyUserData, IntPtr[] args);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_create(
        out IntPtr res,
        IntPtr mpv,
        MpvRenderParam* parameters);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_set_update_callback(
        IntPtr ctx,
        IntPtr callback,
        IntPtr callbackCtx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong mpv_render_context_update(IntPtr ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_render(IntPtr ctx, MpvRenderParam* parameters);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_report_swap(IntPtr ctx);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_free(IntPtr ctx);

    public static string GetErrorMessage(int code)
    {
        var ptr = mpv_error_string(code);
        return ptr == IntPtr.Zero ? $"mpv error {code}" : Marshal.PtrToStringUTF8(ptr) ?? $"mpv error {code}";
    }

    public static string? GetPropertyString(IntPtr mpv, string name)
    {
        if (mpv == IntPtr.Zero) return null;
        var ptr = mpv_get_property_string(mpv, name);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUTF8(ptr);
        }
        finally
        {
            mpv_free(ptr);
        }
    }

    public static bool TryGetPropertyDouble(IntPtr mpv, string name, out double value)
    {
        value = 0;
        if (mpv == IntPtr.Zero) return false;
        double local = 0;
        var rc = mpv_get_property(mpv, name, MpvFormat.Double, &local);
        if (rc < 0) return false;
        value = local;
        return true;
    }

    public static bool TryGetPropertyInt64(IntPtr mpv, string name, out long value)
    {
        value = 0;
        if (mpv == IntPtr.Zero) return false;
        long local = 0;
        var rc = mpv_get_property(mpv, name, MpvFormat.Int64, &local);
        if (rc < 0) return false;
        value = local;
        return true;
    }

    public static bool TryGetPropertyFlag(IntPtr mpv, string name, out bool value)
    {
        value = false;
        if (mpv == IntPtr.Zero) return false;
        int local = 0;
        var rc = mpv_get_property(mpv, name, MpvFormat.Flag, &local);
        if (rc < 0) return false;
        value = local != 0;
        return true;
    }

    public static int SetPropertyDouble(IntPtr mpv, string name, double value)
    {
        if (mpv == IntPtr.Zero) return -1;
        return mpv_set_property(mpv, name, MpvFormat.Double, &value);
    }

    public static int SetPropertyInt64(IntPtr mpv, string name, long value)
    {
        if (mpv == IntPtr.Zero) return -1;
        return mpv_set_property(mpv, name, MpvFormat.Int64, &value);
    }

    public static int SetPropertyFlag(IntPtr mpv, string name, bool value)
    {
        if (mpv == IntPtr.Zero) return -1;
        int local = value ? 1 : 0;
        return mpv_set_property(mpv, name, MpvFormat.Flag, &local);
    }

    public static int Command(IntPtr mpv, params string[] args) => InvokeCommand(mpv, async: false, args);

    public static int CommandAsync(IntPtr mpv, params string[] args) => InvokeCommand(mpv, async: true, args);

    private static int InvokeCommand(IntPtr mpv, bool async, string[] args)
    {
        if (mpv == IntPtr.Zero || args.Length == 0) return -1;
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var bytes = Encoding.UTF8.GetBytes(args[i]);
                var mem = Marshal.AllocHGlobal(bytes.Length + 1);
                Marshal.Copy(bytes, 0, mem, bytes.Length);
                Marshal.WriteByte(mem, bytes.Length, 0);
                ptrs[i] = mem;
            }
            ptrs[args.Length] = IntPtr.Zero;
            return async ? mpv_command_async(mpv, 0, ptrs) : mpv_command(mpv, ptrs);
        }
        finally
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (ptrs[i] != IntPtr.Zero)
                    Marshal.FreeHGlobal(ptrs[i]);
            }
        }
    }
}
