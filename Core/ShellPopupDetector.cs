using System.Diagnostics;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

/// <summary>
/// Answers "is the Start menu, search, a jump list, a thumbnail preview, the tray overflow
/// or another taskbar flyout open?" so the taskbar is never hidden from under it.
///
/// Class / process names differ between Windows 10 and 11 (and between Windows 11 builds,
/// as more of the shell moves to XAML), so this checks a union of known names.
/// </summary>
internal sealed class ShellPopupDetector
{
    /// <summary>Shell host processes whose foreground CoreWindow means a shell surface is open.</summary>
    private static readonly HashSet<string> ShellHostProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost", // Start (Win10 1903+, Win11)
        "SearchHost",              // Search (Win11)
        "SearchApp",               // Search (Win10 2004+)
        "SearchUI",                // Cortana/Search (older Win10)
        "ShellExperienceHost",     // Action center, calendar, volume, jump lists (Win10), notifications
        "ShellHost",               // Quick Settings / notification center (newer Win11)
        "explorer",                // Win11 XAML flyouts hosted by Explorer itself
    };

    /// <summary>Window classes that are a taskbar popup whenever they are the foreground window.</summary>
    private static readonly HashSet<string> ForegroundPopupClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",                         // taskbar itself has focus (click, Win+T, Win+B)
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",              // tray overflow (Win10)
        "TopLevelWindowForOverflowXamlIsland",   // tray overflow (Win11)
        "Xaml_WindowedPopupClass",               // XAML popups (Win11 taskbar context menu etc.)
        "XamlExplorerHostIslandWindow",          // Win11 22H2+ jump lists / previews / flyouts
        "DV2ControlHost",                        // legacy Start / jump list host
        "TaskListThumbnailWnd",                  // thumbnail preview (Win10)
        "#32768",                                // classic popup menu
    };

    /// <summary>Window classes that count as an open popup while merely visible near the taskbar.</summary>
    private static readonly HashSet<string> VisiblePopupClasses = new(StringComparer.Ordinal)
    {
        "TaskListThumbnailWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow",
        "Xaml_WindowedPopupClass",
        "DV2ControlHost",
        "#32768",
    };

    private readonly Dictionary<uint, string> _processNames = [];

    /// <summary>
    /// True if a shell popup is open that belongs with the taskbar on <paramref name="monitor"/>.
    /// <paramref name="taskbarRect"/> is used to ignore popups far away from the taskbar.
    /// </summary>
    public bool IsPopupOpen(WinRect monitor, WinRect taskbarRect, out string reason)
    {
        if (IsForegroundPopup(monitor, out reason))
            return true;

        // Visible popup windows next to this taskbar (thumbnails, jump lists and
        // tray menus can be visible without being foreground).
        string found = "";
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            string cls = GetWindowClass(hwnd);
            if (!VisiblePopupClasses.Contains(cls)) return true;
            if (!GetWindowRect(hwnd, out var r) || r.Width < 8 || r.Height < 8) return true;

            // Persistent full-screen hosts are not popups.
            if (r.Width >= monitor.Width && r.Height >= monitor.Height) return true;

            if (IsNearTaskbar(r, monitor, taskbarRect))
            {
                found = cls;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (found.Length > 0)
        {
            reason = $"visible {found}";
            return true;
        }
        return false;
    }

    /// <summary>
    /// Cheap check (no window enumeration) used every tick while the taskbar is hidden:
    /// is Start / search / a shell flyout / the taskbar itself the foreground window on
    /// this monitor? (E.g. the Win key: Start opens, so the taskbar should come up with it.)
    /// </summary>
    public bool IsForegroundPopup(WinRect monitor, out string reason)
    {
        reason = "";
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        string cls = GetWindowClass(fg);
        if (ForegroundPopupClasses.Contains(cls) && OnMonitor(fg, monitor))
        {
            reason = $"foreground {cls}";
            return true;
        }

        if (cls == "Windows.UI.Core.CoreWindow" && OnMonitor(fg, monitor))
        {
            string proc = ProcessName(fg);
            if (ShellHostProcesses.Contains(proc))
            {
                reason = $"foreground CoreWindow of {proc}";
                return true;
            }
        }
        return false;
    }

    private static bool OnMonitor(IntPtr hwnd, WinRect monitor)
    {
        if (!GetWindowRect(hwnd, out var r)) return false;
        return !WinRect.Intersect(r, monitor).IsEmpty;
    }

    /// <summary>
    /// The popup must overlap this monitor and sit within a band next to the taskbar
    /// (a third of the monitor). Jump lists, previews and tray menus all attach to it.
    /// </summary>
    private static bool IsNearTaskbar(WinRect popup, WinRect monitor, WinRect taskbar)
    {
        if (WinRect.Intersect(popup, monitor).IsEmpty) return false;
        var edge = TaskbarLocator.DetectEdge(taskbar, monitor);
        return edge switch
        {
            TaskbarEdge.Bottom => popup.Bottom >= monitor.Bottom - monitor.Height / 3,
            TaskbarEdge.Top    => popup.Top    <= monitor.Top    + monitor.Height / 3,
            TaskbarEdge.Left   => popup.Left   <= monitor.Left   + monitor.Width  / 3,
            TaskbarEdge.Right  => popup.Right  >= monitor.Right  - monitor.Width  / 3,
            _ => false,
        };
    }

    private string ProcessName(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (_processNames.TryGetValue(pid, out var name)) return name;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
        }
        catch
        {
            name = "";
        }
        if (_processNames.Count > 256) _processNames.Clear();
        _processNames[pid] = name;
        return name;
    }
}
