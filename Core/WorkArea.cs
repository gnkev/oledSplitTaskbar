using System.Runtime.InteropServices;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

/// <summary>
/// Changes a monitor's work area WITHOUT broadcasting WM_SETTINGCHANGE, then re-fits the
/// maximized windows on that monitor ourselves.
///
/// Why no broadcast: measured on Windows 11 (build 26300), SPI_SETWORKAREA with
/// SPIF_SENDCHANGE makes Explorer recompute its taskbar reservation within ~200 ms — it
/// resets the work area AND re-shows hidden taskbars, and every reset is another broadcast,
/// so the two sides loop forever. Without the broadcast Explorer leaves the work area alone,
/// but maximized windows aren't resized either; that's what <see cref="RefitMaximized"/> does.
/// </summary>
internal static class WorkArea
{
    /// <summary>Max px a maximized window's edge may differ from the work area (frame overhang).</summary>
    private const int MaxFrameOverhang = 32;

    public static WinRect Get(IntPtr hMonitor) => GetMonitorInfoFor(hMonitor).rcWork;

    /// <summary>Set the work area of the monitor containing <paramref name="newWork"/> and re-fit its maximized windows.</summary>
    public static bool Set(WinRect newWork)
    {
        var hMon = MonitorFromRect(ref newWork, MONITOR_DEFAULTTONULL);
        if (hMon == IntPtr.Zero)
        {
            Log.Warn($"No monitor for work area {newWork}");
            return false;
        }

        var oldWork = Get(hMon);
        if (oldWork.SameAs(newWork)) return true;

        var rect = newWork;
        if (!SystemParametersInfo(SPI_SETWORKAREA, 0, ref rect, 0))
        {
            Log.Warn($"SPI_SETWORKAREA {newWork} failed (err {Marshal.GetLastWin32Error()})");
            return false;
        }

        int n = RefitMaximized(hMon, oldWork, newWork);
        Log.Info($"Work area {oldWork} -> {newWork}; re-fitted {n} maximized window(s)");
        return true;
    }

    /// <summary>
    /// Move every visible maximized top-level window on the monitor so that it keeps the same
    /// overhang relative to the new work area as it had relative to the old one.
    /// Windows that weren't fitted to the old work area (e.g. already re-fitted by the app
    /// itself, or elevated windows we can't move) are left alone.
    /// </summary>
    private static int RefitMaximized(IntPtr hMon, WinRect oldWork, WinRect newWork)
    {
        int count = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || !IsZoomed(hwnd)) return true;
            if (MonitorFromWindow(hwnd, MONITOR_DEFAULTTONULL) != hMon) return true;
            if (IsCloaked(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var r)) return true;

            int dl = r.Left - oldWork.Left, dt = r.Top - oldWork.Top;
            int dr = r.Right - oldWork.Right, db = r.Bottom - oldWork.Bottom;
            if (Math.Abs(dl) > MaxFrameOverhang || Math.Abs(dt) > MaxFrameOverhang ||
                Math.Abs(dr) > MaxFrameOverhang || Math.Abs(db) > MaxFrameOverhang)
                return true;

            int x  = newWork.Left + dl;
            int y  = newWork.Top + dt;
            int cx = (newWork.Right + dr) - x;
            int cy = (newWork.Bottom + db) - y;

            // ASYNC: never block on a hung window in another process.
            if (SetWindowPos(hwnd, IntPtr.Zero, x, y, cx, cy,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_ASYNCWINDOWPOS))
                count++;
            return true;
        }, IntPtr.Zero);
        return count;
    }

    private static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
}
