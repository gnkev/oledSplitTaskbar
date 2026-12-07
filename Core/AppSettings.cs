using System.Text.Json;
using System.Text.Json.Serialization;

namespace OledSplitTaskbar.Core;

/// <summary>Legacy (v1) monitor identifier: the monitor's screen rect. Only read for migration.</summary>
public sealed class MonitorIdentifier
{
    public int Left   { get; set; }
    public int Top    { get; set; }
    public int Right  { get; set; }
    public int Bottom { get; set; }

    public bool Matches(WinRect r) => Left == r.Left && Top == r.Top && Right == r.Right && Bottom == r.Bottom;
}

/// <summary>Persisted user preferences: %AppData%\OledSplitTaskbar\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string SettingsPath = Path.Combine(Log.Dir, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented          = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Stable IDs (monitor device-interface paths) of monitors whose taskbar auto-hides.</summary>
    public List<string> SelectedMonitorIds { get; set; } = [];

    /// <summary>Friendly names of monitors seen before, so disconnected selections can still be shown.</summary>
    public Dictionary<string, string> KnownMonitorNames { get; set; } = [];

    /// <summary>Pixels at the screen edge that reveal the taskbar.</summary>
    public int TriggerZonePixels { get; set; } = 2;

    /// <summary>Delay after the cursor leaves the taskbar before it hides again.</summary>
    public int HideDelayMs { get; set; } = 400;

    /// <summary>
    /// Pixels left uncovered at the taskbar edge of a selected monitor's expanded work area.
    /// With 0, a maximized window covers every pixel of the monitor, so Windows / the GPU
    /// driver may treat it as a full-screen app (independent flip, VRR), which can visually
    /// freeze the cursor on some systems. 1 avoids that at the cost of a 1 px desktop row.
    /// Always at least 1: the guard can't be turned off (0 from older versions is raised to 1).
    /// </summary>
    public int FullscreenGuardPixels { get; set; } = 1;

    /// <summary>Cursor poll interval.</summary>
    public int PollIntervalMs { get; set; } = 40;

    /// <summary>
    /// Put Windows' global auto-hide setting back to what it was when the app started,
    /// on exit. If false, auto-hide stays OFF after exit.
    /// </summary>
    public bool RestoreAutoHideOnExit { get; set; } = true;

    public bool FirstRun { get; set; } = true;

    /// <summary>Version of the disclaimer the user accepted (0 = never). See Program.DisclaimerVersion.</summary>
    public int AcceptedDisclaimerVersion { get; set; }

    /// <summary>v1 setting, migrated to <see cref="SelectedMonitorIds"/> on first load.</summary>
    public List<MonitorIdentifier>? AutoHideMonitors { get; set; }

    public bool IsSelected(string id) => SelectedMonitorIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    public void SetSelected(string id, bool selected)
    {
        SelectedMonitorIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        if (selected) SelectedMonitorIds.Add(id);
    }

    // ── Persistence ────────────────────────────────────────────────────────────

    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            s = File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOpts) ?? new()
                : new();
        }
        catch (Exception ex)
        {
            Log.Error("Could not read settings, using defaults", ex);
            s = new();
        }

        s.HideDelayMs       = Math.Clamp(s.HideDelayMs, 0, 10_000);
        s.TriggerZonePixels = Math.Clamp(s.TriggerZonePixels, 1, 50);
        s.PollIntervalMs    = Math.Clamp(s.PollIntervalMs, 15, 250);
        s.FullscreenGuardPixels = Math.Clamp(s.FullscreenGuardPixels, 1, 10);
        s.MigrateLegacy();
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch (Exception ex)
        {
            Log.Error("Could not save settings", ex);
        }
    }

    /// <summary>Convert v1 rect-based selections to stable IDs by matching current monitors.</summary>
    private void MigrateLegacy()
    {
        if (AutoHideMonitors is not { Count: > 0 }) return;

        foreach (var m in DisplayInfo.GetAll())
        {
            if (AutoHideMonitors.Any(old => old.Matches(m.Bounds)))
            {
                SetSelected(m.StableId, true);
                KnownMonitorNames[m.StableId] = m.FriendlyName;
                Log.Info($"Migrated v1 selection {m.Bounds} -> {m.StableId}");
            }
        }
        AutoHideMonitors = null;
        Save();
    }
}
