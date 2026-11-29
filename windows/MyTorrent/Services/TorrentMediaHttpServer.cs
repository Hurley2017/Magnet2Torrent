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
        public required TorrentManager Manager { get; init; }
        public required ITorrentManagerFile File { get; init; }
        public FastStreamingPieceRequester? Requester { get; init; }
        public CancellationToken SessionToken { get; init; }
        public long LastPlaybackEndOffset = -1;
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
        _routes[id] = new RegisteredMedia
        {
            Manager = manager,
            File = file,
            Requester = requester,
            SessionToken = sessionToken
        };
        var safeFileName = Uri.EscapeDataString(Path.GetFileName(file.Path) is { Length: > 0 } fn ? fn : "stream.bin");
        return $"{BasePrefix}stream/{id}/{safeFileName}";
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

            var fileLength = media.File.Length;
            ctx.Response.AddHeader("Accept-Ranges", "bytes");
            ctx.Response.AddHeader("Access-Control-Allow-Origin", "*");
            ctx.Response.ContentType = GetMimeType(media.File.Path);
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
        var manager = media.Manager;
        var file = media.File;
        var requester = media.Requester;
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
                var absoluteOffset = file.OffsetInTorrent + pos;
                var pieceIndex = (int)(absoluteOffset / pieceLength);

                // Wait only for the exact piece required by this byte offset
                while (!manager.Bitfield[pieceIndex])
                {
                    ct.ThrowIfCancellationRequested();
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
