using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MyTorrent.Desktop.Platform;

/// <summary>
/// Cross-platform crash-safe single-instance lock + loopback IPC forwarder.
/// Uses an OS-managed exclusive lock file (automatically released on crash across macOS/Windows/Linux)
/// paired with a random per-session authenticated loopback TCP endpoint to forward magnet:? URIs
/// and .torrent paths to the primary running instance.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private readonly string _lockPath;
    private readonly string _endpointPath;
    private FileStream? _lockStream;
    private TcpListener? _ipcListener;
    private CancellationTokenSource? _cts;
    private string _sessionToken = string.Empty;

    private const int MaxTokenLineLength = 128;
    private const int MaxPayloadLineLength = 32 * 1024; // magnet URIs / file paths
    private static readonly TimeSpan ClientReadTimeout = TimeSpan.FromSeconds(5);

    public bool IsPrimaryInstance { get; private set; }
    public event Action<string>? PayloadReceived;

    public SingleInstanceService(string appDataDirectory)
    {
        Directory.CreateDirectory(appDataDirectory);
        _lockPath = Path.Combine(appDataDirectory, "mytorrent.instance.lock");
        _endpointPath = Path.Combine(appDataDirectory, "mytorrent.ipc.endpoint");
    }

    public bool TryAcquirePrimary()
    {
        try
        {
            _lockStream = new FileStream(
                _lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);

            _sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _ipcListener = new TcpListener(IPAddress.Loopback, 0);
            _ipcListener.Start();
            var port = ((IPEndPoint)_ipcListener.LocalEndpoint).Port;

            WriteEndpointFile($"{port}:{_sessionToken}");
            _cts = new CancellationTokenSource();
            IsPrimaryInstance = true;
            _ = Task.Run(() => ListenLoopAsync(_cts.Token));
            return true;
        }
        catch (IOException)
        {
            IsPrimaryInstance = false;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            IsPrimaryInstance = false;
            return false;
        }
    }

    private void WriteEndpointFile(string contents)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(_endpointPath, contents);
            return;
        }

        // The endpoint file holds the session auth token: create it owner-read/write only (0600)
        // *before* any secret is written, so other local users can never read it.
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        };
        using (var fs = new FileStream(_endpointPath, options))
        using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            writer.Write(contents);
        }
        // UnixCreateMode only applies on creation; enforce on pre-existing (stale) files too.
        File.SetUnixFileMode(_endpointPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>
    /// Reads a single line of at most <paramref name="maxLength"/> characters.
    /// Returns null on EOF with no data; throws <see cref="InvalidDataException"/> if the limit is exceeded.
    /// </summary>
    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxLength, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[1];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (read == 0)
                return sb.Length == 0 ? null : sb.ToString();

            var ch = buffer[0];
            if (ch == '\n')
                return sb.ToString().TrimEnd('\r');

            if (sb.Length >= maxLength)
                throw new InvalidDataException("IPC line exceeds maximum length.");
            sb.Append(ch);
        }
    }

    public async Task<bool> ForwardToPrimaryAsync(string payload, CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(_endpointPath)) return false;
            var raw = (await File.ReadAllTextAsync(_endpointPath, ct).ConfigureAwait(false)).Trim();
            var sep = raw.IndexOf(':');
            if (sep <= 0 || !int.TryParse(raw[..sep], out var port)) return false;
            var token = raw[(sep + 1)..].Trim();

            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            await client.ConnectAsync(IPAddress.Loopback, port, timeoutCts.Token).ConfigureAwait(false);

            await using var stream = client.GetStream();
            var wire = $"{token}\n{payload}\n";
            var bytes = Encoding.UTF8.GetBytes(wire);
            await stream.WriteAsync(bytes, timeoutCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _ipcListener != null)
        {
            try
            {
                using var client = await _ipcListener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8);

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(ClientReadTimeout);

                var tokenLine = await ReadBoundedLineAsync(reader, MaxTokenLineLength, readCts.Token).ConfigureAwait(false);
                if (!string.Equals(tokenLine?.Trim(), _sessionToken, StringComparison.Ordinal))
                    continue;

                var payload = await ReadBoundedLineAsync(reader, MaxPayloadLineLength, readCts.Token).ConfigureAwait(false);
                if (payload != null)
                    PayloadReceived?.Invoke(payload);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Ignore malformed, oversized or slow client connection (per-client read timeout)
            }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _ipcListener?.Stop(); } catch { }
        try { _cts?.Dispose(); } catch { }
        try
        {
            if (IsPrimaryInstance && File.Exists(_endpointPath))
                File.Delete(_endpointPath);
        }
        catch { }
        try { _lockStream?.Dispose(); } catch { }
        _lockStream = null;
        _ipcListener = null;
    }
}
