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

            File.WriteAllText(_endpointPath, $"{port}:{_sessionToken}");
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

                var tokenLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.Equals(tokenLine?.Trim(), _sessionToken, StringComparison.Ordinal))
                    continue;

                var payload = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (payload != null)
                    PayloadReceived?.Invoke(payload);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Ignore malformed client connection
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
