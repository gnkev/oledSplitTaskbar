using System.Runtime.InteropServices;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

/// <summary>
/// Reads / writes Windows' global taskbar auto-hide flag (the "Automatically hide the
/// taskbar" toggle). It applies to every taskbar, so the app keeps it OFF while running.
/// </summary>
internal static class GlobalAutoHide
{
    /// <summary>Raw ABM_GETSTATE value (ABS_AUTOHIDE | ABS_ALWAYSONTOP bits).</summary>
    public static int GetState()
    {
        var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
        return (int)SHAppBarMessage(ABM_GETSTATE, ref abd).ToUInt32();
    }

    public static bool IsEnabled() => (GetState() & ABS_AUTOHIDE) != 0;

    public static void SetState(int state)
    {
        var abd = new APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
            hWnd   = FindWindow(TaskbarLocator.PrimaryClass, null),
            lParam = new IntPtr(state),
        };
        SHAppBarMessage(ABM_SETSTATE, ref abd);
        Log.Info($"Global taskbar state set to 0x{state:X} (auto-hide {((state & ABS_AUTOHIDE) != 0 ? "ON" : "OFF")})");
    }

    /// <summary>Turns auto-hide off if it is on. Returns true if it changed anything.</summary>
    public static bool EnsureDisabled()
    {
        int state = GetState();
        if ((state & ABS_AUTOHIDE) == 0) return false;
        SetState(state & ~ABS_AUTOHIDE);
        return true;
    }
}
