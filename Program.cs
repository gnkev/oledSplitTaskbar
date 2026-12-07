using OledSplitTaskbar.Core;

namespace OledSplitTaskbar;

internal static class Program
{
    /// <summary>Display version, e.g. "0.5.0-beta" (from &lt;Version&gt; in the .csproj).</summary>
    public static readonly string Version =
        (typeof(Program).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion
        ?? "unknown";

    /// <summary>Bump when DISCLAIMER.md changes materially, so users are asked again.</summary>
    private const int DisclaimerVersion = 1;

    private static TaskbarController? _controller;

    // Kept in a static field so the GC can't collect the delegate while Windows holds it.
    private static NativeMethods.ConsoleCtrlHandler? _consoleHandler;

    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "OledSplitTaskbar_SingleInstance_v1", out bool isNewInstance);
        if (!isNewInstance)
        {
            MessageBox.Show(
                "OledSplitTaskbar is already running.\nLook for its icon in the system tray.",
                "OledSplitTaskbar", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();

        // 0. Pre-rename builds ("OledTaskbarFix") would fight over the same taskbars.
        if (LegacyMigration.IsOldVersionRunning())
        {
            MessageBox.Show(
                "An older version of this app (OledTaskbarFix) is still running.\n\n" +
                "Exit it from its tray icon first, then start OledSplitTaskbar again.",
                "OledSplitTaskbar", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        LegacyMigration.MigrateDataFolder();   // before anything writes to the new folder

        Log.Info($"──── Starting OledSplitTaskbar {Version} on {Environment.OSVersion} ────");
        Log.Info($"Build: {BuildStamp()}");
        LegacyMigration.MigrateStartupEntry();

        var settings = AppSettings.Load();
        var stale    = RecoveryState.TryLoad();

        // 1. Nothing is changed on the system until the disclaimer has been accepted once.
        if (settings.AcceptedDisclaimerVersion < DisclaimerVersion)
        {
            if (!AskToAcceptDisclaimer())
            {
                Log.Info("Disclaimer declined; exiting without changing anything");
                if (stale is not null)
                {
                    stale.RestoreSystem();     // undo a previous unclean exit, fully
                    RecoveryState.Delete();
                }
                return;
            }
            settings.AcceptedDisclaimerVersion = DisclaimerVersion;
            settings.Save();
            Log.Info($"Disclaimer v{DisclaimerVersion} accepted");
        }

        // 2. A previous run that didn't exit cleanly (killed, crashed, power loss) left a
        //    recovery file. Undo what it did first, and keep ITS idea of the user's original
        //    auto-hide setting (the current one is the value we forced).
        int originalTaskbarState;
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

        // 3. Write the recovery file BEFORE changing anything.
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

        // 4. Restore on every way out we can catch.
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

    /// <summary>One-time, explicit acceptance of the beta / no-warranty terms (OK = accept).</summary>
    private static bool AskToAcceptDisclaimer()
    {
        var answer = MessageBox.Show(
            $"OledSplitTaskbar {Version} is BETA software.\n\n" +
            "While running, it changes system-wide taskbar and desktop settings (it puts them back " +
            "when it exits), including making taskbars transparent and resizing maximized windows.\n\n" +
            "It is provided \"AS IS\", WITHOUT WARRANTY OF ANY KIND. To the maximum extent permitted " +
            "by law, the author and contributors are not liable for any damage or loss arising from " +
            "its use, including display burn-in, data loss or system instability. You use it at your " +
            "own risk. Full terms: DISCLAIMER.md and LICENSE.\n\n" +
            "Click OK to accept these terms and continue, or Cancel to exit.",
            "OledSplitTaskbar: disclaimer",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        return answer == DialogResult.OK;
    }

    /// <summary>Which binary is running (path + compile time), so logs from stale builds are obvious.</summary>
    private static string BuildStamp()
    {
        try
        {
            // Normal build: the dll holds the code. Single-file publish: only the exe exists.
            string file = Path.Combine(AppContext.BaseDirectory, "OledSplitTaskbar.dll");
            if (!File.Exists(file)) file = Environment.ProcessPath ?? "";
            return $"{Environment.ProcessPath} (compiled {File.GetLastWriteTime(file):yyyy-MM-dd HH:mm:ss})";
        }
        catch
        {
            return Environment.ProcessPath ?? "unknown";
        }
    }
}
