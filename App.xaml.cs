using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using GeminiDesk.Services;

namespace GeminiDesk;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\GeminiDesk_SingleInstance_Mutex_v1";
    private const string SingleInstancePipeName = "GeminiDesk_SingleInstance_Pipe_v1";

    private Mutex? _instanceMutex;
    private CancellationTokenSource? _pipeCts;
    private MainWindow? _mainWindow;

    private static volatile bool _isShuttingDown;

    public static bool IsShuttingDown
    {
        get => _isShuttingDown;
        private set => _isShuttingDown = value;
    }

    public static void RequestShutdown()
    {
        if (IsShuttingDown) return;
        IsShuttingDown = true;

        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(() => app.Shutdown());
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppPaths.EnsureDirectories();
        WireGlobalExceptionHandlers();

        StartupMode startupMode = ParseStartupMode(e.Args);
        string wakeCommand = ParseWakeCommand(e.Args);

        bool createdNew;
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out createdNew);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Single-instance mutex initialization failed.", ex);
            createdNew = true;
        }

        if (!createdNew)
        {
            AppLogger.Info($"Second instance detected; forwarding command '{wakeCommand}' to running instance.");
            SendCommandToRunningInstance(wakeCommand);
            Shutdown(0);
            return;
        }

        AppLogger.Info($"GeminiDesk starting (Arch={RuntimeInformation.ProcessArchitecture}, Runtime={RuntimeInformation.FrameworkDescription}, Mode={startupMode}, Args='{string.Join(" ", e.Args)}').");

        StartSingleInstancePipeServer();

        _mainWindow = new MainWindow(startupMode);
        MainWindow = _mainWindow;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;

        try
        {
            _pipeCts?.Cancel();
            _pipeCts?.Dispose();
        }
        catch { }

        try
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        catch { }

        AppLogger.Info("GeminiDesk exited cleanly.");
        base.OnExit(e);
    }

    private void WireGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            AppLogger.Error("Unhandled WPF Dispatcher exception.", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            AppLogger.Error($"Unhandled AppDomain exception (IsTerminating={args.IsTerminating}).", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLogger.Error("Unobserved Task exception.", args.Exception);
            args.SetObserved();
        };
    }

    private void StartSingleInstancePipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        var ct = _pipeCts.Token;

        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        SingleInstancePipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct);

                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? command = await reader.ReadLineAsync(ct);

                    if (!string.IsNullOrWhiteSpace(command))
                    {
                        string trimmed = command.Trim();
                        AppLogger.Info($"Received single-instance command: {trimmed}");

                        _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                        {
                            _mainWindow?.HandleExternalCommand(trimmed);
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Single-instance pipe server warning: {ex.Message}");
                    try { await Task.Delay(250, ct); } catch { break; }
                }
            }
        }, ct);
    }

    private static void SendCommandToRunningInstance(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", SingleInstancePipeName, PipeDirection.Out);
            client.Connect(timeout: 1500);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine(command);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not signal existing GeminiDesk instance: {ex.Message}");
        }
    }

    private static StartupMode ParseStartupMode(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.Equals("--pill-preview", StringComparison.OrdinalIgnoreCase))
                return StartupMode.PillPreview;
            if (arg.Equals("--pill", StringComparison.OrdinalIgnoreCase))
                return StartupMode.Pill;
            if (arg.Equals("--tray", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                return StartupMode.Tray;
        }

        return StartupMode.Full;
    }

    private static string ParseWakeCommand(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.Equals("--pill-preview", StringComparison.OrdinalIgnoreCase))
                return "SHOW_PILL_PREVIEW";
            if (arg.Equals("--pill", StringComparison.OrdinalIgnoreCase))
                return "SHOW_PILL";
            if (arg.Equals("--mini", StringComparison.OrdinalIgnoreCase))
                return "SHOW_MINI";
            if (arg.Equals("--reload-css", StringComparison.OrdinalIgnoreCase))
                return "RELOAD_CSS";
            if (arg.Equals("--quit", StringComparison.OrdinalIgnoreCase))
                return "QUIT";
        }

        return "SHOW_FULL";
    }
}
