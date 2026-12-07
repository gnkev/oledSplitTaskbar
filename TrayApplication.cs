using System.Diagnostics;
using System.Reflection;
using OledSplitTaskbar.Core;

namespace OledSplitTaskbar;

/// <summary>
/// System-tray-only application (no main window).
///
/// Menu:
///  • One checkbox per connected monitor (friendly name, resolution, primary) — checked = auto-hide
///  • Previously selected monitors that are currently disconnected (greyed label, click to forget)
///  • Start with Windows
///  • Open log folder
///  • Exit (restores taskbars, work areas and the global auto-hide setting)
/// </summary>
public sealed class TrayApplication : ApplicationContext
{
    private readonly NotifyIcon        _tray;
    private readonly Icon              _icon;
    private readonly TaskbarController _controller;
    private readonly AppSettings       _settings;

    internal TrayApplication(AppSettings settings, TaskbarController controller)
    {
        _settings   = settings;
        _controller = controller;
        _icon       = BuildTrayIcon();

        _tray = new NotifyIcon
        {
            Icon             = _icon,
            Text             = $"OledSplitTaskbar {Program.Version}",
            Visible          = true,
            ContextMenuStrip = BuildMenu(),
        };

        // Left-click opens the menu too. NotifyIcon's internal ShowContextMenu() calls
        // SetForegroundWindow first, which is what lets the menu close on click-outside.
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowContextMenuMethod?.Invoke(_tray, null);
        };

        _controller.Start();

        if (_settings.FirstRun)
        {
            _settings.FirstRun = false;
            _settings.Save();
            _tray.ShowBalloonTip(6000, "OledSplitTaskbar is running",
                "Click the tray icon and check the monitor(s) whose taskbar should auto-hide (e.g. your OLED).",
                ToolTipIcon.Info);
        }
    }

    // ── Context menu ──────────────────────────────────────────────────────────

    private static readonly MethodInfo? ShowContextMenuMethod =
        typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) => RefreshMenu(menu);   // rebuilt each time so it's always current
        RefreshMenu(menu);
        return menu;
    }

    private void RefreshMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();

        menu.Items.Add(new ToolStripMenuItem("Auto-hide taskbar on:")
        {
            Enabled   = false,
            ForeColor = SystemColors.GrayText,
        });

        var monitors = DisplayInfo.GetAll();
        foreach (var m in monitors)
        {
            var item = new ToolStripMenuItem(m.Label)
            {
                Checked     = _settings.IsSelected(m.StableId),
                ToolTipText = m.StableId,
                Tag         = m.StableId,
            };
            item.Click += MonitorItem_Click;
            menu.Items.Add(item);
        }

        // Selected monitors that aren't connected right now
        foreach (var id in _settings.SelectedMonitorIds
                     .Where(id => monitors.All(m => !string.Equals(m.StableId, id, StringComparison.OrdinalIgnoreCase)))
                     .ToList())
        {
            string name = _settings.KnownMonitorNames.TryGetValue(id, out var n) ? n : "Unknown monitor";
            var item = new ToolStripMenuItem($"{name}  (disconnected)")
            {
                Checked     = true,
                ForeColor   = SystemColors.GrayText,
                ToolTipText = "Not connected. Click to forget this selection.",
                Tag         = id,
            };
            item.Click += MonitorItem_Click;
            menu.Items.Add(item);
        }

        menu.Items.Add(new ToolStripSeparator());

        var guard = new ToolStripMenuItem("Cursor-freeze guard (leave 1 px at bottom)")
        {
            Checked     = _settings.FullscreenGuardPixels > 0,
            ToolTipText = "Stops maximized windows covering every pixel of an auto-hide monitor, " +
                          "so Windows/the GPU driver don't treat them as full-screen apps.",
        };
        guard.Click += (_, _) =>
        {
            _settings.FullscreenGuardPixels = _settings.FullscreenGuardPixels > 0 ? 0 : 1;
            _settings.Save();
            Log.Info($"User set cursor-freeze guard to {_settings.FullscreenGuardPixels} px");
            _controller.UpdateSettings(_settings);
        };
        menu.Items.Add(guard);

        var startup = new ToolStripMenuItem("Start with Windows") { Checked = StartupHelper.IsEnabled() };
        startup.Click += (_, _) => StartupHelper.SetEnabled(!StartupHelper.IsEnabled());
        menu.Items.Add(startup);

        var logs = new ToolStripMenuItem("Open log folder");
        logs.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Log.Dir);
                Process.Start(new ProcessStartInfo { FileName = Log.Dir, UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error("Open log folder failed", ex); }
        };
        menu.Items.Add(logs);

        menu.Items.Add(new ToolStripSeparator());

        var exit = new ToolStripMenuItem("Exit");
        exit.Click += (_, _) => ExitCleanly();
        menu.Items.Add(exit);

        menu.Items.Add(new ToolStripMenuItem($"OledSplitTaskbar {Program.Version}")
        {
            Enabled   = false,
            ForeColor = SystemColors.GrayText,
        });
    }

    private void MonitorItem_Click(object? sender, EventArgs e)
    {
        if (sender is not ToolStripMenuItem { Tag: string id }) return;

        bool select = !_settings.IsSelected(id);
        _settings.SetSelected(id, select);
        _settings.Save();
        Log.Info($"User {(select ? "selected" : "deselected")} {id}");
        _controller.UpdateSettings(_settings);
    }

    // ── Exit ──────────────────────────────────────────────────────────────────

    private void ExitCleanly()
    {
        _controller.Shutdown("user chose Exit");
        _tray.Visible = false;
        ExitThread();
    }

    protected override void ExitThreadCore()
    {
        _controller.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _icon.Dispose();
        base.ExitThreadCore();
    }

    // ── Icon (drawn in code, no resource needed) ──────────────────────────────

    private static Icon BuildTrayIcon()
    {
        const int S = 32;
        using var bmp = new Bitmap(S, S);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);

            using var border = new Pen(Color.FromArgb(80, 80, 80), 1.5f);
            g.DrawRectangle(border, 1, 1, S - 3, S - 8);

            using var screen = new SolidBrush(Color.FromArgb(10, 10, 10));
            g.FillRectangle(screen, 2, 2, S - 5, S - 10);

            using var bar = new SolidBrush(Color.FromArgb(0, 200, 200));
            g.FillRectangle(bar, 2, S - 10, S - 5, 4);

            using var dot = new SolidBrush(Color.White);
            g.FillEllipse(dot, 4, S - 9, 3, 3);

            using var stand = new Pen(Color.FromArgb(80, 80, 80), 1.5f);
            g.DrawLine(stand, S / 2, S - 7, S / 2, S - 2);
            g.DrawLine(stand, S / 2 - 5, S - 2, S / 2 + 5, S - 2);
        }

        // Icon.FromHandle doesn't own the HICON: clone it into a managed icon, then free it.
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }
}
