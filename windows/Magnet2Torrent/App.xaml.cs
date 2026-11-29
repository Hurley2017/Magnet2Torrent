using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Magnet2Torrent;

public partial class App : Application
{
    private const string MutexName = "Local\\Magnet2Torrent_SingleInstance_Mutex_v2";
    private const string PipeName = "Magnet2Torrent_SingleInstance_Pipe_v2";

    private Mutex? _instanceMutex;
    private CancellationTokenSource? _pipeCts;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var initialMagnet = e.Args.FirstOrDefault(a => a.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase));

        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            if (!string.IsNullOrWhiteSpace(initialMagnet))
            {
                ForwardMagnetToPrimaryInstance(initialMagnet);
            }
            Shutdown(0);
            return;
        }

        _pipeCts = new CancellationTokenSource();
        StartPipeServer(_pipeCts.Token);

        _mainWindow = new MainWindow(initialMagnet);
        MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    private static void ForwardMagnetToPrimaryInstance(string magnetUri)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(magnetUri);
        }
        catch
        {
            // Ignore if primary instance is closing
        }
    }

    private void StartPipeServer(CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(line) &&
                        line.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
                    {
                        _ = Dispatcher.BeginInvoke(() => _mainWindow?.HandleExternalMagnet(line.Trim()));
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(300, ct).ConfigureAwait(false);
                }
            }
        }, ct);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _pipeCts?.Cancel();
            _pipeCts?.Dispose();
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        catch
        {
            // Ignore mutex cleanup race
        }
        base.OnExit(e);
    }
}
