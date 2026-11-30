using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MonoTorrent;
using MonoTorrent.Client;

namespace MyTorrent.Services;

/// <summary>
/// Concurrent local HTTP range server backed directly by MonoTorrent's DiskManager
/// and verified piece Bitfield so media players can issue parallel HEAD/Range probes
/// (including MP4 moov seeks) and stream subtitles without aborting primary playback.
/// </summary>
public sealed class TorrentMediaHttpServer : IAsyncDisposable
{
    private sealed class RegisteredMedia
    {
        private readonly object _sync = new();
        private TorrentManager _manager;
        private ITorrentManagerFile _file;
        private FastStreamingPieceRequester? _requester;
        private volatile bool _migrating;

        public RegisteredMedia(TorrentManager manager, ITorrentManagerFile file, FastStreamingPieceRequester? requester, CancellationToken sessionToken)
        {
            _manager = manager;
            _file = file;
            _requester = requester;
            SessionToken = sessionToken;
        }

        public CancellationToken SessionToken { get; }
        public long LastPlaybackEndOffset = -1;
        public bool IsMigrating => _migrating;

        public void SetMigrating(bool migrating) => _migrating = migrating;

        public (TorrentManager Manager, ITorrentManagerFile File, FastStreamingPieceRequester? Requester) Snapshot()
        {
            lock (_sync)
                return (_manager, _file, _requester);
        }

        public void UpdateTarget(TorrentManager manager, ITorrentManagerFile file, FastStreamingPieceRequester? requester)
        {
            lock (_sync)
            {
                _manager = manager;
                _file = file;
                _requester = requester;
                _migrating = false;
            }
        }
    }

    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<string, RegisteredMedia> _routes = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _serverCts = new();
    private readonly Task _acceptLoop;

    public string BasePrefix { get; }

    public TorrentMediaHttpServer()
    {
        var port = AllocateLoopbackPort();
        BasePrefix = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(BasePrefix);
        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_serverCts.Token));
    }

    private static int AllocateLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    public string Register(
        TorrentManager manager,
        ITorrentManagerFile file,
        FastStreamingPieceRequester? requester,
        CancellationToken sessionToken)
    {
        var id = Guid.NewGuid().ToString("N");
        _routes[id] = new RegisteredMedia(manager, file, requester, sessionToken);
        var safeFileName = Uri.EscapeDataString(Path.GetFileName(file.Path) is { Length: > 0 } fn ? fn : "stream.bin");
        return $"{BasePrefix}stream/{id}/{safeFileName}";
    }

    public void BeginMigration(TorrentManager oldManager)
    {
        foreach (var media in _routes.Values)
        {
            if (ReferenceEquals(media.Snapshot().Manager, oldManager))
                media.SetMigrating(true);
        }
    }

    public void CancelMigration(TorrentManager oldManager)
    {
        foreach (var media in _routes.Values)
        {
            if (ReferenceEquals(media.Snapshot().Manager, oldManager))
                media.SetMigrating(false);
        }
    }

    public int CompleteMigration(
        TorrentManager oldManager,
        TorrentManager newManager,
        Func<ITorrentManagerFile, ITorrentManagerFile?> resolveFile,
        Func<ITorrentManagerFile, FastStreamingPieceRequester?>? resolveRequester = null)
    {
        var updated = 0;
        foreach (var media in _routes.Values)
        {
            var snap = media.Snapshot();
            if (!ReferenceEquals(snap.Manager, oldManager)) continue;

            var nextFile = resolveFile(snap.File);
            if (nextFile == null)
            {
                media.SetMigrating(false);
                continue;
            }

            media.UpdateTarget(newManager, nextFile, resolveRequester?.Invoke(nextFile));
            updated++;
        }
        return updated;
    }

    public void ClearRoutes()
    {
        _routes.Clear();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext? ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleContextSafeAsync(ctx), CancellationToken.None);
        }
    }

    private async Task HandleContextSafeAsync(HttpListenerContext ctx)
    {
        try
        {
            var segments = (ctx.Request.Url?.AbsolutePath ?? string.Empty)
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2 ||
                !string.Equals(segments[0], "stream", StringComparison.OrdinalIgnoreCase) ||
                !_routes.TryGetValue(segments[1], out var media))
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }

            var (_, initialFile, _) = media.Snapshot();
            var fileLength = initialFile.Length;
            ctx.Response.AddHeader("Accept-Ranges", "bytes");
            ctx.Response.AddHeader("Access-Control-Allow-Origin", "*");
            ctx.Response.ContentType = GetMimeType(initialFile.Path);
            ctx.Response.SendChunked = false;

            if (string.Equals(ctx.Request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentLength64 = fileLength;
                ctx.Response.Close();
                return;
            }

            if (fileLength == 0)
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentLength64 = 0;
                ctx.Response.Close();
                return;
            }

            var rangeHeader = ctx.Request.Headers["Range"];
            if (!TryParseRange(rangeHeader, fileLength, out var start, out var end, out var isPartial))
            {
                ctx.Response.StatusCode = 416;
                ctx.Response.AddHeader("Content-Range", $"bytes */{fileLength}");
                ctx.Response.Close();
                return;
            }

            ctx.Response.StatusCode = isPartial ? 206 : 200;
            if (isPartial)
                ctx.Response.AddHeader("Content-Range", $"bytes {start}-{end}/{fileLength}");
            ctx.Response.ContentLength64 = end - start + 1;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_serverCts.Token, media.SessionToken);
            var ct = linkedCts.Token;

            await StreamRangeAsync(ctx.Response.OutputStream, media, start, end, fileLength, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on close or seek disconnect
        }
        catch (HttpListenerException)
        {
            // Player disconnected cleanly
        }
        catch (IOException)
        {
            // Socket closed by LibVLC during seek or stop
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
        }
        finally
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private static async Task StreamRangeAsync(
        Stream output,
        RegisteredMedia media,
        long start,
        long end,
        long totalLength,
        CancellationToken ct)
    {
        var (manager, file, requester) = media.Snapshot();
        var pieceLength = Math.Max(1, manager.Torrent?.PieceLength ?? 262_144);
        var requestLen = end - start + 1;

        var isTailProbe =
            totalLength > (long)pieceLength * 4 &&
            start >= Math.Max(0, totalLength - Math.Max((long)pieceLength * 2, 4L * 1024 * 1024)) &&
            requestLen <= 2L * 1024 * 1024;

        if (requester != null)
        {
            if (isTailProbe)
            {
                requester.SetTailProbe(file, start);
            }
            else if (media.LastPlaybackEndOffset < 0 || Math.Abs(start - media.LastPlaybackEndOffset) > (long)pieceLength * 6)
            {
                requester.SeekToPosition(file, start);
            }
            else
            {
                requester.ReadToPosition(file, start);
            }
        }

        const int chunkSize = 256 * 1024;
        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        var flushedPieces = new HashSet<int>();
        FileStream? fs = null;
        string? openedPath = null;

        try
        {
            var pos = start;
            while (pos <= end && !ct.IsCancellationRequested)
            {
                if (media.IsMigrating)
                {
                    if (fs != null)
                    {
                        await fs.DisposeAsync().ConfigureAwait(false);
                        fs = null;
                        openedPath = null;
                    }
                    await Task.Delay(30, ct).ConfigureAwait(false);
                    continue;
                }

                var latest = media.Snapshot();
                if (!ReferenceEquals(latest.Manager, manager))
                {
                    manager = latest.Manager;
                    file = latest.File;
                    requester = latest.Requester;
                    pieceLength = Math.Max(1, manager.Torrent?.PieceLength ?? 262_144);
                    flushedPieces.Clear();
                    if (fs != null)
                    {
                        await fs.DisposeAsync().ConfigureAwait(false);
                        fs = null;
                        openedPath = null;
                    }
                }

                var absoluteOffset = file.OffsetInTorrent + pos;
                var pieceIndex = (int)(absoluteOffset / pieceLength);

                // Wait only for the exact piece required by this byte offset
                while (media.IsMigrating || !manager.Bitfield[pieceIndex])
                {
                    ct.ThrowIfCancellationRequested();
                    if (media.IsMigrating)
                    {
                        await Task.Delay(30, ct).ConfigureAwait(false);
                        continue;
                    }

                    var cur = media.Snapshot();
                    if (!ReferenceEquals(cur.Manager, manager))
                    {
                        manager = cur.Manager;
                        file = cur.File;
                        requester = cur.Requester;
                        pieceLength = Math.Max(1, manager.Torrent?.PieceLength ?? 262_144);
                        flushedPieces.Clear();
                        if (fs != null)
                        {
                            await fs.DisposeAsync().ConfigureAwait(false);
                            fs = null;
                            openedPath = null;
                        }
                        continue;
                    }

                    if (manager.State is TorrentState.Stopped or TorrentState.Error)
                        return;

                    if (requester != null)
                    {
                        if (isTailProbe)
                            requester.SetTailProbe(file, pos);
                        else
                            requester.ReadToPosition(file, pos);
                    }

                    await Task.Delay(30, ct).ConfigureAwait(false);
                }

                var pieceEndInTorrent = (long)(pieceIndex + 1) * pieceLength - 1;
                var pieceEndInFile = pieceEndInTorrent - file.OffsetInTorrent;
                var toRead = (int)Math.Min(chunkSize, Math.Min(end, pieceEndInFile) - pos + 1);
                if (toRead <= 0) break;

                if (!file.BitField.AllTrue && flushedPieces.Add(pieceIndex))
                {
                    await manager.Engine!.DiskManager.FlushAsync(manager, pieceIndex, pieceIndex).ConfigureAwait(false);
                }

                var diskPath = ResolveReadableFilePath(file);
                if (diskPath == null)
                {
                    await manager.Engine!.DiskManager.FlushAsync(manager, pieceIndex, pieceIndex).ConfigureAwait(false);
                    diskPath = ResolveReadableFilePath(file);
                    if (diskPath == null)
                        throw new FileNotFoundException($"Torrent stream file not yet on disk: {file.Path}");
                }

                if (fs == null || !string.Equals(openedPath, diskPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (fs != null) await fs.DisposeAsync().ConfigureAwait(false);
                    openedPath = diskPath;
                    fs = new FileStream(diskPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
                }

                if (fs.Position != pos)
                    fs.Seek(pos, SeekOrigin.Begin);

                var totalRead = 0;
                while (totalRead < toRead)
                {
                    var n = await fs.ReadAsync(buffer.AsMemory(totalRead, toRead - totalRead), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    totalRead += n;
                }

                if (totalRead == 0)
                {
                    await manager.Engine!.DiskManager.FlushAsync(manager, pieceIndex, pieceIndex).ConfigureAwait(false);
                    await Task.Delay(25, ct).ConfigureAwait(false);
                    continue;
                }

                await output.WriteAsync(buffer.AsMemory(0, totalRead), ct).ConfigureAwait(false);
                pos += totalRead;

                if (!isTailProbe)
                {
                    media.LastPlaybackEndOffset = pos;
                    requester?.ReadToPosition(file, pos);
                }
            }

            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (fs != null) await fs.DisposeAsync().ConfigureAwait(false);
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string? ResolveReadableFilePath(ITorrentManagerFile file)
    {
        if (!string.IsNullOrEmpty(file.FullPath) && File.Exists(file.FullPath))
            return file.FullPath;
        if (!string.IsNullOrEmpty(file.DownloadCompleteFullPath) && File.Exists(file.DownloadCompleteFullPath))
            return file.DownloadCompleteFullPath;
        if (!string.IsNullOrEmpty(file.DownloadIncompleteFullPath) && File.Exists(file.DownloadIncompleteFullPath))
            return file.DownloadIncompleteFullPath;
        return null;
    }

    public static bool TryParseRange(string? rangeHeader, long totalLength, out long start, out long end, out bool isPartial)
    {
        start = 0;
        end = Math.Max(0, totalLength - 1);
        isPartial = false;

        if (string.IsNullOrWhiteSpace(rangeHeader) ||
            !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        isPartial = true;
        var spec = rangeHeader["bytes=".Length..].Split(',')[0].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0) return false;

        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();

        if (string.IsNullOrEmpty(left))
        {
            if (!long.TryParse(right, out var suffix) || suffix <= 0) return false;
            start = Math.Max(0, totalLength - suffix);
            end = totalLength - 1;
            return start <= end;
        }

        if (!long.TryParse(left, out start) || start < 0 || start >= totalLength)
            return false;

        if (string.IsNullOrEmpty(right))
        {
            end = totalLength - 1;
        }
        else
        {
            if (!long.TryParse(right, out end) || end < start) return false;
            end = Math.Min(end, totalLength - 1);
        }

        return true;
    }

    private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".avi" => "video/x-msvideo",
        ".mov" => "video/quicktime",
        ".ts" => "video/mp2t",
        ".mp3" => "audio/mpeg",
        ".flac" => "audio/flac",
        ".aac" => "audio/aac",
        ".ogg" => "audio/ogg",
        ".srt" => "application/x-subrip",
        ".ass" or ".ssa" => "text/plain",
        ".vtt" => "text/vtt",
        _ => "application/octet-stream"
    };

    public async ValueTask DisposeAsync()
    {
        try { _serverCts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        try { await _acceptLoop.ConfigureAwait(false); } catch { }
        _serverCts.Dispose();
    }
}
