using System.Text.Json;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

public sealed class MonitorWorkArea
{
    public WinRect Bounds   { get; set; }
    public WinRect WorkArea { get; set; }
}

/// <summary>
/// "What the desktop looked like before we touched it", written to disk BEFORE the app
/// changes anything and deleted on clean exit. If the process is killed (Task Manager,
/// crash that bypasses handlers, power loss), the next launch finds this file and puts
/// the taskbars, work areas and global auto-hide flag back.
/// </summary>
public sealed class RecoveryState
{
    private static readonly string FilePath = Path.Combine(Log.Dir, "recovery.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        IncludeFields = true,   // WinRect uses public fields
    };

    /// <summary>Global ABM state (ABS_* bits) as found when the app started.</summary>
    public int OriginalTaskbarState { get; set; }

    /// <summary>Whether to put <see cref="OriginalTaskbarState"/> back on exit.</summary>
    public bool RestoreAutoHide { get; set; } = true;

    /// <summary>Taskbar-visible work area per monitor (keyed by bounds).</summary>
    public List<MonitorWorkArea> Monitors { get; set; } = [];

    /// <summary>
    /// Original GWL_EXSTYLE of each taskbar we made layered, keyed by HWND (hex). HWNDs are
    /// only valid for the Explorer session; after an Explorer restart the new taskbars are
    /// untouched anyway.
    /// </summary>
    public Dictionary<string, int> OriginalExStyles { get; set; } = [];

    private static string Key(IntPtr hwnd) => hwnd.ToInt64().ToString("X");

    /// <summary>Record a taskbar's original extended style (first time only) and persist.</summary>
    public void RememberExStyle(IntPtr hwnd, int exStyle)
    {
        if (OriginalExStyles.TryAdd(Key(hwnd), exStyle))
            Save();
    }

    // ── Persistence ────────────────────────────────────────────────────────────

    public static RecoveryState? TryLoad()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<RecoveryState>(File.ReadAllText(FilePath), JsonOpts);
        }
        catch (Exception ex)
        {
            Log.Error("Could not read recovery file", ex);
        }
        return null;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Could not write recovery file", ex);
        }
    }

    public static void Delete()
    {
        try { File.Delete(FilePath); } catch { }
    }

    public void Remember(WinRect bounds, WinRect workArea)
    {
        Monitors.RemoveAll(m => m.Bounds.SameAs(bounds));
        Monitors.Add(new MonitorWorkArea { Bounds = bounds, WorkArea = workArea });
    }

    // ── Restore ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Show every taskbar, give every monitor its taskbar-visible work area back, then
    /// restore the global auto-hide flag (which makes Explorer recompute work areas itself
    /// if auto-hide was originally on). Safe to call from any thread, and more than once.
    /// </summary>
    public void RestoreSystem()
    {
        try
        {
            // Opaque again first (alpha-0 hide), then un-hide anything SW_HIDE'd by v1/v2.
            foreach (var tb in TaskbarLocator.FindAll())
            {
                int? orig = OriginalExStyles.TryGetValue(Key(tb.Hwnd), out var o) ? o : null;
                TaskbarVisibility.Restore(tb.Hwnd, orig);
            }
            TaskbarLocator.ShowAll();

            var taskbars = TaskbarLocator.FindAll();
            foreach (var m in DisplayInfo.GetAll())
            {
                WinRect? target = Monitors.FirstOrDefault(s => s.Bounds.SameAs(m.Bounds))?.WorkArea;

                if (target is null)
                {
                    // Unknown monitor (e.g. layout changed since): derive from its taskbar.
                    var tb = taskbars.FirstOrDefault(t => t.Monitor == m.Handle);
                    if (tb is null) continue;
                    var edge  = TaskbarLocator.DetectEdge(tb.Rect, m.Bounds);
                    int thick = TaskbarLocator.Thickness(tb.Rect, m.Bounds, edge);
                    if (thick < 8) continue;
                    target = TaskbarLocator.WorkAreaWithTaskbar(m.Bounds, edge, thick);
                }

                var wa = target.Value;
                if (wa.IsEmpty || wa.SameAs(m.WorkArea)) continue;
                WorkArea.Set(wa);   // silent + re-fit maximized windows (see WorkArea.cs)
                Log.Info($"Restored work area of {m.GdiName} to {wa}");
            }

            if (RestoreAutoHide && GlobalAutoHide.GetState() != OriginalTaskbarState)
                GlobalAutoHide.SetState(OriginalTaskbarState);
        }
        catch (Exception ex)
        {
            Log.Error("RestoreSystem failed", ex);
        }
    }
}
