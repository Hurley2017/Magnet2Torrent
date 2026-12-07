using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MonoTorrent;
using MonoTorrent.Client;

namespace MyTorrent.Services;

/// <summary>
/// Cross-platform concurrent local HTTP/1.1 Range server built on TcpListener and backed
/// directly by MonoTorrent's DiskManager and verified piece Bitfield. Replaces System.Net.HttpListener
/// for reliable parallel Range probes, clean cancellation, and live stream-to-download migration
/// across macOS, Windows, and Linux.
/// </summary>
public sealed class TorrentMediaHttpServer : IAsyncDisposable
{
    private const int MaxHeaderBytes = 32 * 1024;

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

    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<string, RegisteredMedia> _routes = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _serverCts = new();
    private readonly Task _acceptLoop;

    public string BasePrefix { get; }
    public int Port { get; }

    public TorrentMediaHttpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BasePrefix = $"http://127.0.0.1:{Port}/";
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_serverCts.Token));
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

    /// <summary>
    /// Computes the contiguous buffered-ahead fraction [0..1] from the given playback fraction
    /// so the video player can draw a buffered bar ahead of the playhead.
    /// </summary>
    public double GetBufferedEndFraction(string? streamUri, double playbackFraction)
    {
        if (string.IsNullOrWhiteSpace(streamUri) || !Uri.TryCreate(streamUri, UriKind.Absolute, out var uri))
            return Math.Clamp(playbackFraction, 0, 1);

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || !_routes.TryGetValue(segments[1], out var media))
            return Math.Clamp(playbackFraction, 0, 1);

        var (manager, file, _) = media.Snapshot();
        var pieceLength = Math.Max(1, manager.Torrent?.PieceLength ?? 262_144);
        return ComputeContiguousBufferedEndFraction(file, manager.Bitfield, pieceLength, playbackFraction);
    }

    /// <summary>
    /// Two-stage stream buffer for the seek bar:
    /// <c>VerifiedEnd</c> is the end of fully downloaded and hash-verified contiguous pieces ahead of the
    /// playhead (data the player can actually consume); <c>InProgressEnd</c> extends it by the bytes already
    /// received for the first still-incomplete piece, which is not consumable until the piece finishes.
    /// </summary>
    public StreamBufferRanges GetBufferRanges(string? streamUri, double playbackFraction)
    {
        var clampedPlay = Math.Clamp(playbackFraction, 0, 1);
        if (string.IsNullOrWhiteSpace(streamUri) || !Uri.TryCreate(streamUri, UriKind.Absolute, out var uri))
            return new StreamBufferRanges(clampedPlay, clampedPlay);

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || !_routes.TryGetValue(segments[1], out var media))
            return new StreamBufferRanges(clampedPlay, clampedPlay);

        var (manager, file, requester) = media.Snapshot();
        var pieceLength = Math.Max(1, manager.Torrent?.PieceLength ?? 262_144);
        return ComputeBufferRanges(file, manager.Bitfield, pieceLength, playbackFraction,
            requester == null ? null : requester.GetPartialPieceBytes);
    }

    public static StreamBufferRanges ComputeBufferRanges(
        ITorrentManagerFile file,
        ReadOnlyBitField? bitfield,
        int pieceLength,
        double playbackFraction,
        Func<int, long>? partialPieceBytes)
    {
        var verified = ComputeContiguousBufferedEndFraction(file, bitfield, pieceLength, playbackFraction);
        if (file.Length <= 0 || bitfield == null || bitfield.Length == 0 || partialPieceBytes == null ||
            file.BitField.AllTrue || verified >= 1.0)
            return new StreamBufferRanges(verified, verified);

        var startPiece = Math.Clamp(file.StartPieceIndex, 0, bitfield.Length - 1);
        var endPiece = Math.Clamp(file.EndPieceIndex, startPiece, bitfield.Length - 1);

        // First piece (at/after the playhead) that is still missing: that is the one blocking playback.
        var clampedPlay = Math.Clamp(playbackFraction, 0.0, 1.0);
        var playOffset = (long)(clampedPlay * file.Length);
        var firstMissing = (int)Math.Clamp((file.OffsetInTorrent + playOffset) / Math.Max(1, pieceLength), startPiece, endPiece);
        while (firstMissing <= endPiece && bitfield[firstMissing]) firstMissing++;
        if (firstMissing > endPiece)
            return new StreamBufferRanges(verified, verified);

        var received = Math.Max(0, partialPieceBytes(firstMissing));
        var progressAbsolute = (long)firstMissing * pieceLength + received;
        var progressInFile = Math.Clamp(progressAbsolute - file.OffsetInTorrent, 0, file.Length);
        var inProgress = Math.Clamp((double)progressInFile / file.Length, 0.0, 1.0);
        return new StreamBufferRanges(verified, Math.Max(verified, inProgress));
    }

    public static double ComputeContiguousBufferedEndFraction(
        ITorrentManagerFile file,
        ReadOnlyBitField? bitfield,
        int pieceLength,
        double playbackFraction)
    {
        var clampedPlay = Math.Clamp(playbackFraction, 0.0, 1.0);
        if (file.Length <= 0 || bitfield == null || bitfield.Length == 0)
            return clampedPlay;

        if (file.BitField.AllTrue)
            return 1.0;

        var startPiece = Math.Clamp(file.StartPieceIndex, 0, bitfield.Length - 1);
        var endPiece = Math.Clamp(file.EndPieceIndex, startPiece, bitfield.Length - 1);
        var currentOffset = (long)(clampedPlay * file.Length);
        var currentPiece = (int)Math.Clamp((file.OffsetInTorrent + currentOffset) / Math.Max(1, pieceLength), startPiece, endPiece);

        var lastContiguous = currentPiece - 1;
        for (var p = currentPiece; p <= endPiece; p++)
        {
            if (!bitfield[p]) break;
            lastContiguous = p;
        }

        if (lastContiguous < currentPiece)
            return clampedPlay;

        var bufferedEndAbsolute = (long)(lastContiguous + 1) * pieceLength;
        var bufferedInFile = Math.Clamp(bufferedEndAbsolute - file.OffsetInTorrent, 0, file.Length);
        return Math.Max(clampedPlay, Math.Clamp((double)bufferedInFile / file.Length, 0.0, 1.0));
    }

    public void ClearRoutes()
    {
        _routes.Clear();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            client.NoDelay = true;
            _ = Task.Run(() => HandleClientSafeAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientSafeAsync(TcpClient client, CancellationToken serverCt)
    {
        using var ownedClient = client;
        try
        {
            await using var stream = client.GetStream();
            var request = await ReadHttpRequestAsync(stream, serverCt).ConfigureAwait(false);
            if (request == null)
                return;

            var (method, targetPath, headers) = request.Value;

            if (string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseHeadersAsync(stream, 204, "No Content", new Dictionary<string, string>
                {
                    ["Access-Control-Allow-Origin"] = "*",
                    ["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS",
                    ["Access-Control-Allow-Headers"] = "Range",
                    ["Connection"] = "close"
                }, serverCt).ConfigureAwait(false);
                return;
            }

            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                await WriteSimpleStatusAsync(stream, 405, "Method Not Allowed", serverCt).ConfigureAwait(false);
                return;
            }

            var pathOnly = targetPath;
            var qIdx = pathOnly.IndexOf('?');
            if (qIdx >= 0) pathOnly = pathOnly[..qIdx];

            var segments = pathOnly.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2 ||
                !string.Equals(segments[0], "stream", StringComparison.OrdinalIgnoreCase) ||
                !_routes.TryGetValue(segments[1], out var media))
            {
                await WriteSimpleStatusAsync(stream, 404, "Not Found", serverCt).ConfigureAwait(false);
                return;
            }

            var (_, initialFile, _) = media.Snapshot();
            var fileLength = initialFile.Length;
            var mimeType = GetMimeType(initialFile.Path);

            if (string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseHeadersAsync(stream, 200, "OK", new Dictionary<string, string>
                {
                    ["Accept-Ranges"] = "bytes",
                    ["Access-Control-Allow-Origin"] = "*",
                    ["Content-Type"] = mimeType,
                    ["Content-Length"] = fileLength.ToString(),
                    ["Connection"] = "close"
                }, serverCt).ConfigureAwait(false);
                return;
            }

            if (fileLength == 0)
            {
                await WriteResponseHeadersAsync(stream, 200, "OK", new Dictionary<string, string>
                {
                    ["Accept-Ranges"] = "bytes",
                    ["Access-Control-Allow-Origin"] = "*",
                    ["Content-Type"] = mimeType,
                    ["Content-Length"] = "0",
                    ["Connection"] = "close"
                }, serverCt).ConfigureAwait(false);
                return;
            }

            headers.TryGetValue("Range", out var rangeHeader);
            if (!TryParseRange(rangeHeader, fileLength, out var start, out var end, out var isPartial))
            {
                await WriteResponseHeadersAsync(stream, 416, "Range Not Satisfiable", new Dictionary<string, string>
                {
                    ["Accept-Ranges"] = "bytes",
                    ["Access-Control-Allow-Origin"] = "*",
                    ["Content-Range"] = $"bytes */{fileLength}",
                    ["Content-Length"] = "0",
                    ["Connection"] = "close"
                }, serverCt).ConfigureAwait(false);
                return;
            }

            var responseHeaders = new Dictionary<string, string>
            {
                ["Accept-Ranges"] = "bytes",
                ["Access-Control-Allow-Origin"] = "*",
                ["Content-Type"] = mimeType,
                ["Content-Length"] = (end - start + 1).ToString(),
                ["Connection"] = "close"
            };
            if (isPartial)
                responseHeaders["Content-Range"] = $"bytes {start}-{end}/{fileLength}";

            await WriteResponseHeadersAsync(
                stream,
                isPartial ? 206 : 200,
                isPartial ? "Partial Content" : "OK",
                responseHeaders,
                serverCt).ConfigureAwait(false);

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt, media.SessionToken);
            await StreamRangeAsync(stream, media, start, end, fileLength, linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on close or seek disconnect
        }
        catch (IOException)
        {
            // Player disconnected cleanly during seek or stop
        }
        catch (SocketException)
        {
            // Peer reset connection
        }
        catch
        {
            // Swallow unexpected connection error to protect accept loop
        }
    }

    private static async Task<(string Method, string Target, Dictionary<string, string> Headers)?> ReadHttpRequestAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(4096);
        using var headerMs = new MemoryStream(1024);
        try
        {
            using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var foundEnd = false;
            while (headerMs.Length < MaxHeaderBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxHeaderBytes - (int)headerMs.Length)), readTimeoutCts.Token)
                    .ConfigureAwait(false);
                if (read == 0) break;
                headerMs.Write(buffer, 0, read);

                var span = headerMs.GetBuffer().AsSpan(0, (int)headerMs.Length);
                if (span.IndexOf("\r\n\r\n"u8) >= 0)
                {
                    foundEnd = true;
                    break;
                }
            }

            if (!foundEnd) return null;

            var rawText = Encoding.ASCII.GetString(headerMs.GetBuffer(), 0, (int)headerMs.Length);
            var endIdx = rawText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (endIdx < 0) return null;

            var headerBlock = rawText[..endIdx];
            var lines = headerBlock.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;

            var reqParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (reqParts.Length < 2) return null;

            var method = reqParts[0].Trim();
            var target = reqParts[1].Trim();
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 1; i < lines.Length; i++)
            {
                var colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                var key = lines[i][..colon].Trim();
                var value = lines[i][(colon + 1)..].Trim();
                headers[key] = value;
            }

            return (method, target, headers);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task WriteSimpleStatusAsync(Stream stream, int code, string reason, CancellationToken ct)
    {
        await WriteResponseHeadersAsync(stream, code, reason, new Dictionary<string, string>
        {
            ["Content-Length"] = "0",
            ["Connection"] = "close"
        }, ct).ConfigureAwait(false);
    }

    private static async Task WriteResponseHeadersAsync(
        Stream stream,
        int statusCode,
        string reasonPhrase,
        Dictionary<string, string> headers,
        CancellationToken ct)
    {
        var sb = new StringBuilder(256);
        sb.Append("HTTP/1.1 ").Append(statusCode).Append(' ').Append(reasonPhrase).Append("\r\n");
        foreach (var kvp in headers)
        {
            sb.Append(kvp.Key).Append(": ").Append(kvp.Value).Append("\r\n");
        }
        sb.Append("\r\n");
        var bytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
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

        var tailWindow = Math.Max((long)pieceLength * 2, 8L * 1024 * 1024);
        var isTailProbe =
            totalLength > (long)pieceLength * 4 &&
            start >= Math.Max(0, totalLength - tailWindow) &&
            (requestLen <= 2L * 1024 * 1024 || media.LastPlaybackEndOffset < totalLength / 2);

        if (requester != null)
        {
            if (isTailProbe)
            {
                requester.SetTailProbe(file, start);
            }
            else if (media.LastPlaybackEndOffset < 0 ||
                     Math.Abs(start - media.LastPlaybackEndOffset) > (long)pieceLength * 6 ||
                     start < media.LastPlaybackEndOffset - pieceLength)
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
        try { await _acceptLoop.ConfigureAwait(false); } catch { }
        _serverCts.Dispose();
    }
}
