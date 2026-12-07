using System.Runtime.InteropServices;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

/// <summary>
/// Hides / reveals a taskbar by making it fully transparent (layered, alpha 0) instead of
/// calling ShowWindow(SW_HIDE).
///
/// Why: measured on Windows 11 (build 26300), every ShowWindow show/hide of the PRIMARY
/// taskbar (Shell_TrayWnd) makes Explorer recompute and broadcast the work area — once on
/// show, twice on hide — so maximized windows shrink and grow on every reveal (flicker).
/// Changing only the layered alpha generates no show/hide notification: Explorer keeps
/// treating the taskbar as visible, never recomputes, and never "re-shows" it. An alpha-0
/// layered window is also click-through, so the strip behaves like empty screen.
/// </summary>
internal static class TaskbarVisibility
{
    /// <summary>
    /// Make the taskbar invisible + click-through. If it wasn't layered yet, its original
    /// extended style is recorded via <paramref name="rememberOriginal"/> first.
    /// </summary>
    public static bool Hide(IntPtr hwnd, Action<IntPtr, int> rememberOriginal)
    {
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((ex & WS_EX_LAYERED) == 0)
        {
            rememberOriginal(hwnd, ex);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED);
        }
        bool ok = SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA);
        if (!ok) Log.Warn($"SetLayeredWindowAttributes(0x{hwnd:X}, 0) failed (err {Marshal.GetLastWin32Error()})");
        return ok;
    }

    /// <summary>Make the taskbar fully opaque again (keeps the layered style).</summary>
    public static void Show(IntPtr hwnd)
    {
        if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0)
            SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
    }

    /// <summary>True while the taskbar is layered with alpha 0 (i.e. our hide is still in effect).</summary>
    public static bool IsHidden(IntPtr hwnd)
    {
        if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) == 0) return false;
        return GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags)
            && (flags & LWA_ALPHA) != 0 && alpha == 0;
    }

    /// <summary>
    /// Undo everything: opaque, and drop WS_EX_LAYERED if the original style didn't have it.
    /// With no recorded original, the window is only made opaque (always safe).
    /// </summary>
    public static void Restore(IntPtr hwnd, int? originalExStyle)
    {
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((ex & WS_EX_LAYERED) == 0) return;

        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        if (originalExStyle is int orig && (orig & WS_EX_LAYERED) == 0)
            SetWindowLong(hwnd, GWL_EXSTYLE, ex & ~WS_EX_LAYERED);
    }
}
