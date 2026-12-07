using OledTaskbarFix.Core;

namespace OledTaskbarFix;

internal static class Program
{
    /// <summary>Display version, e.g. "0.5.0-beta" (from &lt;Version&gt; in the .csproj).</summary>
    public static readonly string Version =
        (typeof(Program).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion
        ?? "unknown";

    private static TaskbarController? _controller;

    // Kept in a static field so the GC can't collect the delegate while Windows holds it.
    private static NativeMethods.ConsoleCtrlHandler? _consoleHandler;

    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "OledTaskbarFix_SingleInstance_v1", out bool isNewInstance);
        if (!isNewInstance)
        {
            MessageBox.Show(
                "OledTaskbarFix is already running.\nLook for its icon in the system tray.",
                "OledTaskbarFix", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Log.Info($"──── Starting OledTaskbarFix {Version} on {Environment.OSVersion} ────");
        Log.Info($"Build: {BuildStamp()}");

        // 1. A previous run that didn't exit cleanly (killed, crashed, power loss) left a
        //    recovery file. Undo what it did first, and keep ITS idea of the user's original
        //    auto-hide setting (the current one is the value we forced).
        int originalTaskbarState;
        var stale = RecoveryState.TryLoad();
        if (stale is not null)
        {
            Log.Warn("Previous run did not exit cleanly; restoring taskbars and work areas");
            stale.RestoreAutoHide = false;   // we're about to force it off again anyway
            stale.RestoreSystem();
            originalTaskbarState = stale.OriginalTaskbarState;
        }
        else
        {
            originalTaskbarState = GlobalAutoHide.GetState();
        }

        var settings = AppSettings.Load();

        // 2. Write the recovery file BEFORE changing anything.
        var recovery = new RecoveryState
        {
            OriginalTaskbarState = originalTaskbarState,
            RestoreAutoHide      = settings.RestoreAutoHideOnExit,
            Monitors             = stale?.Monitors ?? [],
        };
        recovery.Save();
        Log.Info($"Original global taskbar state 0x{originalTaskbarState:X} (auto-hide " +
                 $"{((originalTaskbarState & NativeMethods.ABS_AUTOHIDE) != 0 ? "ON" : "OFF")})");

        _controller = new TaskbarController(settings, recovery);

        // 3. Restore on every way out we can catch.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Log.Error("Unhandled UI exception", e.Exception);
            _controller?.Shutdown("UI thread exception");
            Application.Exit();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled exception", e.ExceptionObject as Exception);
            _controller?.Shutdown("unhandled exception");
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _controller?.Shutdown("process exit");

        // Only fires when the process is attached to a console (e.g. started from a
        // terminal with a console host); harmless otherwise.
        _consoleHandler = ctrlType =>
        {
            _controller?.Shutdown($"console control event {ctrlType}");
            return false;   // let the default handler terminate the process
        };
        NativeMethods.SetConsoleCtrlHandler(_consoleHandler, true);

        Application.Run(new TrayApplication(settings, _controller));

        _controller.Shutdown("message loop ended");
        Log.Info("Exited cleanly");
    }

    /// <summary>Which binary is running (path + compile time), so logs from stale builds are obvious.</summary>
    private static string BuildStamp()
    {
        try
        {
            // Normal build: the dll holds the code. Single-file publish: only the exe exists.
            string file = Path.Combine(AppContext.BaseDirectory, "OledTaskbarFix.dll");
            if (!File.Exists(file)) file = Environment.ProcessPath ?? "";
            return $"{Environment.ProcessPath} (compiled {File.GetLastWriteTime(file):yyyy-MM-dd HH:mm:ss})";
        }
        catch
        {
            return Environment.ProcessPath ?? "unknown";
        }
    }
}
