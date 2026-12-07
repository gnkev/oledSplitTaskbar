using Microsoft.Win32;

namespace OledSplitTaskbar.Core;

/// <summary>
/// One-time migration from the pre-0.5 name "OledTaskbarFix": data folder, "Start with
/// Windows" entry, and a guard against running side by side with an old build.
/// </summary>
internal static class LegacyMigration
{
    private const string OldName    = "OledTaskbarFix";
    private const string OldMutex   = "OledTaskbarFix_SingleInstance_v1";
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>
    /// True if an old-named build is running. Two copies would fight over the same
    /// taskbars and work areas, so the new one must not start.
    /// </summary>
    public static bool IsOldVersionRunning()
    {
        try
        {
            using var m = Mutex.OpenExisting(OldMutex);
            return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException)       { return true;  }
        catch                                     { return false; }
    }

    /// <summary>
    /// Moves %AppData%\OledTaskbarFix to the new folder (settings, a pending recovery file,
    /// logs). Must run before anything writes to the new folder (e.g. the log).
    /// </summary>
    public static void MigrateDataFolder()
    {
        string oldDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), OldName);
        if (!Directory.Exists(oldDir) || Directory.Exists(Log.Dir)) return;

        try
        {
            Directory.Move(oldDir, Log.Dir);
            Log.Info($"Migrated data folder {oldDir} -> {Log.Dir}");
        }
        catch (Exception moveError)
        {
            // Fall back to copying (e.g. a file in the old folder is open somewhere).
            try
            {
                Directory.CreateDirectory(Log.Dir);
                foreach (var file in Directory.GetFiles(oldDir))
                    File.Copy(file, Path.Combine(Log.Dir, Path.GetFileName(file)), overwrite: false);
                Log.Warn($"Could not move {oldDir} ({moveError.Message}); copied its files instead");
            }
            catch (Exception copyError)
            {
                Log.Error($"Could not migrate {oldDir}", copyError);
            }
        }
    }

    /// <summary>The old "Start with Windows" value points at the old exe name; replace it.</summary>
    public static void MigrateStartupEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(OldName) is null) return;

            key.DeleteValue(OldName, throwOnMissingValue: false);
            StartupHelper.SetEnabled(true);
            Log.Info("Migrated the \"Start with Windows\" entry from the old name");
        }
        catch (Exception ex)
        {
            Log.Error("Could not migrate the \"Start with Windows\" entry", ex);
        }
    }
}
