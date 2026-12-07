using System.Diagnostics;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

internal enum BarMode
{
    /// <summary>Not selected: Explorer owns it, we don't touch it.</summary>
    Unmanaged,
    /// <summary>Selected, taskbar hidden, work area expanded to the full monitor.</summary>
    Hidden,
    /// <summary>Selected, taskbar shown as an overlay; work area stays expanded.</summary>
    Revealed,
}

/// <summary>Runtime state for one taskbar window.</summary>
internal sealed class ManagedBar
{
    public required IntPtr         Hwnd      { get; init; }
    public required bool           IsPrimary { get; init; }
    public required DisplayMonitor Monitor   { get; init; }
    public required TaskbarEdge    Edge      { get; init; }

    /// <summary>Taskbar rect when shown (refreshed on reveal).</summary>
    public WinRect TaskbarRect     { get; set; }
    /// <summary>Work area this monitor has with its taskbar visible (what we restore to).</summary>
    public WinRect NaturalWorkArea { get; set; }
    /// <summary>False if the taskbar couldn't be measured yet (still parked off-screen).</summary>
    public bool    Measured        { get; set; }

    public bool    Selected        { get; set; }
    public BarMode Mode            { get; set; } = BarMode.Unmanaged;
    public long    HideDeadline    { get; set; }   // Stopwatch ms; 0 = none

    // Work-area enforcement bookkeeping
    public long        NextFixAllowed { get; set; }
    public Queue<long> RecentFixes    { get; } = new();
    public int         ReHideCount    { get; set; }

    public string Name => $"{Monitor.GdiName} '{Monitor.FriendlyName}'";
}

/// <summary>
/// Per-monitor taskbar auto-hide. Everything runs on the UI thread (WinForms timer, no
/// locks); only the slow SPI_SETWORKAREA broadcast is pushed to <see cref="WorkAreaWriter"/>.
///
/// Selected monitor:   taskbar made transparent + click-through (layered alpha 0, see
///                     TaskbarVisibility for why not SW_HIDE), work area = full monitor rect.
///                     Cursor at the edge, or Start/search in the foreground → taskbar made
///                     opaque as an overlay (work area NOT shrunk).
///                     Cursor gone for HideDelayMs and no shell popup open → transparent again.
/// Other monitors:     left to Explorer (global auto-hide is forced OFF so it reserves space).
/// Every tick:         verify the hidden state and the expanded work area, re-apply if
///                     Explorer reverted either (rate-limited, with back-off).
/// </summary>
public sealed class TaskbarController : IDisposable
{
    private const int  MinThickness        = 8;     // px; below this the taskbar is "off-screen"
    private const int  OverTaskbarMargin   = 4;
    private const long FingerprintEveryMs  = 2000;
    private const long FixMinIntervalMs    = 150;
    private const int  FixBurstLimit       = 10;    // fixes per FixBurstWindowMs before backing off
    private const long FixBurstWindowMs    = 10_000;
    private const long FixBackoffMs        = 3000;

    private readonly RecoveryState      _recovery;
    private readonly ShellPopupDetector _popups = new();
    private readonly WorkAreaWriter     _writer = new();
    private readonly Stopwatch          _clock  = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _tick     = new();
    private readonly System.Windows.Forms.Timer _redetect = new();
    private readonly int _uiThreadId = Environment.CurrentManagedThreadId;

    private AppSettings      _settings;
    private ShellEventWindow? _events;
    private List<ManagedBar> _bars = [];
    private string           _fingerprint = "";
    private long             _nextFingerprintCheck;
    private int              _measureRetries;
    private int              _shutdown;     // 0/1, Interlocked
    private long             _lastTickErrorLog;

    public TaskbarController(AppSettings settings, RecoveryState recovery)
    {
        _settings = settings;
        _recovery = recovery;

        _tick.Interval = settings.PollIntervalMs;
        _tick.Tick    += (_, _) => Tick();

        _redetect.Tick += (_, _) =>
        {
            _redetect.Stop();
            Redetect();
        };
    }

    private long Now => _clock.ElapsedMilliseconds;

    // ── Lifecycle ──────────────────────────────────────────────────────────────

    public void Start()
    {
        _events = new ShellEventWindow();
        _events.EnvironmentChanged += reason => ScheduleRedetect(500, reason);
        _events.WorkAreaChanged    += OnWorkAreaChanged;
        _events.SessionEnding      += () => Shutdown("session ending");

        // Global auto-hide applies to every taskbar, so it must be off. Explorer needs a
        // moment to move the taskbars back on-screen before we can measure them.
        bool changed = GlobalAutoHide.EnsureDisabled();
        ScheduleRedetect(changed ? 1000 : 50, "startup");
        _tick.Start();
    }

    /// <summary>
    /// Show every taskbar, restore every work area and the global auto-hide flag.
    /// Idempotent and callable from any thread (crash handlers, ProcessExit, Ctrl+C).
    /// </summary>
    public void Shutdown(string reason)
    {
        if (Interlocked.Exchange(ref _shutdown, 1) == 1) return;
        Log.Info($"Shutting down ({reason}); restoring taskbars and work areas");

        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            _tick.Stop();
            _redetect.Stop();
        }

        _writer.Dispose();
        _recovery.RestoreSystem();
        RecoveryState.Delete();
    }

    public void Dispose()
    {
        Shutdown("dispose");
        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            _events?.Dispose();
            _tick.Dispose();
            _redetect.Dispose();
        }
    }

    /// <summary>Called after the user changed the selection in the tray menu.</summary>
    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings;
        foreach (var bar in _bars)
            bar.Selected = settings.IsSelected(bar.Monitor.StableId);
        ApplySelection();
    }

    private void ScheduleRedetect(int delayMs, string reason)
    {
        if (_shutdown == 1) return;
        Log.Info($"Re-detect scheduled in {delayMs} ms: {reason}");
        _redetect.Stop();
        _redetect.Interval = Math.Max(1, delayMs);
        _redetect.Start();
    }

    // ── Detection ──────────────────────────────────────────────────────────────

    private void Redetect()
    {
        if (_shutdown == 1) return;
        try
        {
            if (GlobalAutoHide.EnsureDisabled())
            {
                // Someone (the user, in Settings) turned global auto-hide back on.
                Log.Warn("Global auto-hide was re-enabled; turned it off again (it hides every taskbar)");
                ScheduleRedetect(1000, "auto-hide re-disabled");
                return;
            }

            var monitors = DisplayInfo.GetAll();
            var taskbars = TaskbarLocator.FindAll();

            bool namesChanged = false;
            foreach (var m in monitors)
            {
                if (!_settings.KnownMonitorNames.TryGetValue(m.StableId, out var n) || n != m.FriendlyName)
                {
                    _settings.KnownMonitorNames[m.StableId] = m.FriendlyName;
                    namesChanged = true;
                }
            }
            if (namesChanged) _settings.Save();

            var newBars = new List<ManagedBar>();
            bool anyUnmeasured = false;

            foreach (var tb in taskbars)
            {
                var mon = monitors.FirstOrDefault(m => m.Handle == tb.Monitor);
                if (mon is null) continue;

                var old  = _bars.FirstOrDefault(b => b.Hwnd == tb.Hwnd && b.Monitor.Bounds.SameAs(mon.Bounds));
                var edge = TaskbarLocator.DetectEdge(tb.Rect, mon.Bounds);
                int thick = TaskbarLocator.Thickness(tb.Rect, mon.Bounds, edge);

                var bar = new ManagedBar
                {
                    Hwnd      = tb.Hwnd,
                    IsPrimary = tb.IsPrimary,
                    Monitor   = mon,
                    Edge      = edge,
                    Selected  = _settings.IsSelected(mon.StableId),
                    Mode      = old?.Mode ?? BarMode.Unmanaged,
                };

                if (thick >= MinThickness)
                {
                    bar.TaskbarRect = tb.Rect;
                    bar.Measured    = true;

                    bool visible = IsWindowVisible(tb.Hwnd);
                    if (old is { Measured: true } && old.TaskbarRect.SameAs(tb.Rect))
                        bar.NaturalWorkArea = old.NaturalWorkArea;
                    else if (visible && !mon.WorkArea.SameAs(mon.Bounds))
                        bar.NaturalWorkArea = mon.WorkArea;   // Explorer's own value (includes other appbars)
                    else
                        bar.NaturalWorkArea = TaskbarLocator.WorkAreaWithTaskbar(mon.Bounds, edge, thick);
                }
                else if (old is { Measured: true })
                {
                    bar.TaskbarRect     = old.TaskbarRect;
                    bar.NaturalWorkArea = old.NaturalWorkArea;
                    bar.Measured        = true;
                }
                else
                {
                    anyUnmeasured = true;
                    Log.Warn($"Taskbar on {mon.GdiName} is off-screen ({tb.Rect}); will measure again");
                }

                Log.Info($"Taskbar 0x{tb.Hwnd:X} {(tb.IsPrimary ? "primary" : "secondary")} on {mon} " +
                         $"edge={edge} thickness={thick} natural={bar.NaturalWorkArea} selected={bar.Selected} mode={bar.Mode}");
                newBars.Add(bar);
            }

            foreach (var m in monitors.Where(m => taskbars.All(t => t.Monitor != m.Handle)))
                Log.Info($"No taskbar on {m} (\"Show taskbar on all displays\" may be off)");

            _bars = newBars;

            foreach (var bar in _bars.Where(b => b.Measured))
                _recovery.Remember(bar.Monitor.Bounds, bar.NaturalWorkArea);
            _recovery.Save();

            ApplySelection();
            RepairUnselected();

            _fingerprint          = Fingerprint();
            _nextFingerprintCheck = Now + FingerprintEveryMs;

            if (anyUnmeasured && _measureRetries++ < 10)
                ScheduleRedetect(1000, "taskbar not measurable yet");
            else if (!anyUnmeasured)
                _measureRetries = 0;
        }
        catch (Exception ex)
        {
            Log.Error("Redetect failed", ex);
        }
    }

    /// <summary>Monitor rects + taskbar windows. A change means we must re-detect.</summary>
    private static string Fingerprint()
    {
        var parts = new List<string>();
        foreach (var tb in TaskbarLocator.FindAll())
        {
            var info = GetMonitorInfoFor(tb.Monitor);
            parts.Add($"{tb.Hwnd:X}@{tb.Monitor:X}:{info.rcMonitor}");
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join("|", parts);
    }

    // ── Applying the selection ─────────────────────────────────────────────────

    private void ApplySelection()
    {
        GetCursorPos(out var cursor);
        foreach (var bar in _bars.Where(b => b.Measured))
        {
            if (bar.Selected)
            {
                if (bar.Mode == BarMode.Unmanaged)
                {
                    Log.Info($"Now auto-hiding {bar.Name}");
                    if (InTriggerZone(cursor, bar) || OverTaskbar(cursor, bar))
                        bar.Mode = BarMode.Revealed;
                    else
                        Hide(bar);
                }
                else if (bar.Mode == BarMode.Hidden && !TaskbarVisibility.IsHidden(bar.Hwnd))
                {
                    Hide(bar);
                }
                EnsureExpanded(bar, force: true);
            }
            else if (bar.Mode != BarMode.Unmanaged)
            {
                Log.Info($"No longer auto-hiding {bar.Name}");
                Unmanage(bar);
            }
        }
    }

    /// <summary>
    /// A non-selected monitor whose work area still covers the whole monitor while its
    /// taskbar is visible would let maximized windows slide under the taskbar (the Discord
    /// bug). Usually left over from auto-hide or a crash. Put Explorer's value back.
    /// </summary>
    private void RepairUnselected()
    {
        foreach (var bar in _bars.Where(b => b.Measured && !b.Selected))
        {
            var info = GetMonitorInfoFor(bar.Monitor.Handle);
            if (info.rcWork.SameAs(info.rcMonitor) && IsWindowVisible(bar.Hwnd))
            {
                Log.Warn($"{bar.Name}: work area covers the taskbar; restoring {bar.NaturalWorkArea}");
                _writer.Request(bar.Monitor.Bounds, bar.NaturalWorkArea);
            }
        }
    }

    // ── Poll loop ──────────────────────────────────────────────────────────────

    private void Tick()
    {
        if (_shutdown == 1) return;
        try
        {
            if (Now >= _nextFingerprintCheck)
            {
                _nextFingerprintCheck = Now + FingerprintEveryMs;
                if (_bars.Count > 0 && !_redetect.Enabled && Fingerprint() != _fingerprint)
                {
                    ScheduleRedetect(300, "monitor/taskbar topology changed");
                    return;
                }
            }

            if (!GetCursorPos(out var cursor)) return;

            foreach (var bar in _bars)
            {
                if (!bar.Selected || !bar.Measured || bar.Mode == BarMode.Unmanaged) continue;

                if (!IsWindow(bar.Hwnd))
                {
                    ScheduleRedetect(300, $"taskbar window on {bar.Monitor.GdiName} vanished");
                    return;
                }

                if (bar.Mode == BarMode.Hidden) TickHidden(bar, cursor);
                else                            TickRevealed(bar, cursor);

                EnsureExpanded(bar, force: false);
            }
        }
        catch (Exception ex)
        {
            if (Now - _lastTickErrorLog > 5000)
            {
                _lastTickErrorLog = Now;
                Log.Error("Tick failed", ex);
            }
        }
    }

    private void TickHidden(ManagedBar bar, WinPoint cursor)
    {
        if (InTriggerZone(cursor, bar))
        {
            Reveal(bar, "edge");
            return;
        }

        // Start / search / Win+T etc.: Explorer still thinks the taskbar is visible (it is,
        // just transparent), so it won't bring it up by itself — do it like native auto-hide.
        if (_popups.IsForegroundPopup(bar.Monitor.Bounds, out var why))
        {
            Reveal(bar, why);
            return;
        }

        // Explorer (or something) reset the layered style / alpha.
        if (!TaskbarVisibility.IsHidden(bar.Hwnd))
        {
            bar.ReHideCount++;
            if (bar.ReHideCount <= 20 || bar.ReHideCount % 100 == 0)
                Log.Info($"{bar.Name}: taskbar became opaque on its own (#{bar.ReHideCount}); hiding again");
            Hide(bar);
        }
    }

    private void TickRevealed(ManagedBar bar, WinPoint cursor)
    {
        bool keep = OverTaskbar(cursor, bar)
                 || InTriggerZone(cursor, bar)
                 || _popups.IsPopupOpen(bar.Monitor.Bounds, bar.TaskbarRect, out _);

        if (keep)
            bar.HideDeadline = 0;
        else if (bar.HideDeadline == 0)
            bar.HideDeadline = Now + _settings.HideDelayMs;
        else if (Now >= bar.HideDeadline)
            Hide(bar);
    }

    private void OnWorkAreaChanged()
    {
        if (_shutdown == 1) return;
        foreach (var bar in _bars.Where(b => b.Selected && b.Measured && b.Mode != BarMode.Unmanaged))
            EnsureExpanded(bar, force: false);
    }

    // ── Geometry ───────────────────────────────────────────────────────────────

    private bool InTriggerZone(WinPoint c, ManagedBar bar)
    {
        var m = bar.Monitor.Bounds;
        if (!m.Contains(c)) return false;
        int t = _settings.TriggerZonePixels;
        return bar.Edge switch
        {
            TaskbarEdge.Bottom => c.Y >= m.Bottom - t,
            TaskbarEdge.Top    => c.Y <  m.Top + t,
            TaskbarEdge.Left   => c.X <  m.Left + t,
            TaskbarEdge.Right  => c.X >= m.Right - t,
            _ => false,
        };
    }

    private static bool OverTaskbar(WinPoint c, ManagedBar bar)
    {
        var r = bar.TaskbarRect;
        return c.X >= r.Left - OverTaskbarMargin && c.X < r.Right  + OverTaskbarMargin &&
               c.Y >= r.Top  - OverTaskbarMargin && c.Y < r.Bottom + OverTaskbarMargin;
    }

    // ── Actions ────────────────────────────────────────────────────────────────

    /// <summary>Transparent + click-through. The window stays "visible" as far as Explorer knows.</summary>
    private void Hide(ManagedBar bar)
    {
        // Left SW_HIDE'd by an older version / crash: make it visible (transparent) once.
        if (!IsWindowVisible(bar.Hwnd))
        {
            TaskbarVisibility.Hide(bar.Hwnd, _recovery.RememberExStyle);
            ShowWindow(bar.Hwnd, SW_SHOWNA);
        }
        TaskbarVisibility.Hide(bar.Hwnd, _recovery.RememberExStyle);

        if (bar.Mode == BarMode.Revealed) Log.Info($"{bar.Name}: hidden");
        bar.Mode         = BarMode.Hidden;
        bar.HideDeadline = 0;
        EnsureExpanded(bar, force: true);
    }

    /// <summary>Opaque overlay: topmost, no activation, work area left expanded.</summary>
    private void Reveal(ManagedBar bar, string why)
    {
        TaskbarVisibility.Show(bar.Hwnd);
        // Normally already topmost; only touch z-order when Explorer dropped it (e.g. it does
        // that for full-screen apps). Any window-pos change is something Explorer may react to.
        if ((GetWindowLong(bar.Hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0)
            SetWindowPos(bar.Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (GetWindowRect(bar.Hwnd, out var r) &&
            TaskbarLocator.Thickness(r, bar.Monitor.Bounds, bar.Edge) >= MinThickness)
            bar.TaskbarRect = r;

        Log.Info($"{bar.Name}: revealed ({why})");
        bar.Mode         = BarMode.Revealed;
        bar.HideDeadline = 0;
    }

    private void Unmanage(ManagedBar bar)
    {
        int? orig = _recovery.OriginalExStyles.TryGetValue(bar.Hwnd.ToInt64().ToString("X"), out var o) ? o : null;
        TaskbarVisibility.Restore(bar.Hwnd, orig);
        if (!IsWindowVisible(bar.Hwnd))
            ShowWindow(bar.Hwnd, SW_SHOWNA);
        bar.Mode         = BarMode.Unmanaged;
        bar.HideDeadline = 0;
        _writer.Request(bar.Monitor.Bounds, bar.NaturalWorkArea);
    }

    /// <summary>
    /// The work area for a selected monitor: the full monitor rect, minus
    /// <see cref="AppSettings.FullscreenGuardPixels"/> at the taskbar edge so a maximized
    /// window never covers every pixel (see that setting for why).
    /// </summary>
    private WinRect ExpandedWorkArea(ManagedBar bar) =>
        TaskbarLocator.WorkAreaWithTaskbar(bar.Monitor.Bounds, bar.Edge, _settings.FullscreenGuardPixels);

    /// <summary>
    /// Make sure the monitor's work area is the expanded one. Explorer re-asserts the
    /// taskbar's reservation from time to time; we put ours back, rate-limited so a
    /// tug-of-war can't turn into a broadcast storm.
    /// </summary>
    private void EnsureExpanded(ManagedBar bar, bool force)
    {
        var info   = GetMonitorInfoFor(bar.Monitor.Handle);
        var target = ExpandedWorkArea(bar);
        if (info.rcWork.SameAs(target)) return;

        long now = Now;
        if (!force && now < bar.NextFixAllowed) return;

        while (bar.RecentFixes.Count > 0 && now - bar.RecentFixes.Peek() > FixBurstWindowMs)
            bar.RecentFixes.Dequeue();
        bar.RecentFixes.Enqueue(now);

        if (bar.RecentFixes.Count > FixBurstLimit)
        {
            bar.NextFixAllowed = now + FixBackoffMs;
            Log.Warn($"{bar.Name}: work area reset {bar.RecentFixes.Count}x in {FixBurstWindowMs / 1000}s; backing off {FixBackoffMs} ms");
        }
        else
        {
            bar.NextFixAllowed = now + FixMinIntervalMs;
        }

        Log.Info($"{bar.Name}: work area was {info.rcWork}, expanding to {target}");
        _writer.Request(bar.Monitor.Bounds, target);
    }
}
