using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

public enum TaskbarEdge { Bottom, Top, Left, Right }

/// <summary>A taskbar window and the monitor it lives on.</summary>
internal sealed class TaskbarWindow
{
    public IntPtr  Hwnd      { get; init; }
    public bool    IsPrimary { get; init; }   // Shell_TrayWnd vs Shell_SecondaryTrayWnd
    public IntPtr  Monitor   { get; init; }
    public WinRect Rect      { get; init; }
}

/// <summary>Finds every taskbar window, including ones that are currently hidden.</summary>
internal static class TaskbarLocator
{
    public const string PrimaryClass   = "Shell_TrayWnd";
    public const string SecondaryClass = "Shell_SecondaryTrayWnd";

    public static List<TaskbarWindow> FindAll()
    {
        var list = new List<TaskbarWindow>();

        var primary = FindWindow(PrimaryClass, null);
        if (primary != IntPtr.Zero)
            Add(list, primary, isPrimary: true);

        // FindWindowEx with a NULL parent walks top-level windows and, unlike filtering
        // EnumWindows by IsWindowVisible, also returns taskbars that are currently hidden
        // (e.g. left hidden by a previous crash).
        IntPtr after = IntPtr.Zero;
        for (int guard = 0; guard < 64; guard++)
        {
            var hwnd = FindWindowEx(IntPtr.Zero, after, SecondaryClass, null);
            if (hwnd == IntPtr.Zero) break;
            Add(list, hwnd, isPrimary: false);
            after = hwnd;
        }

        return list;
    }

    /// <summary>Show every taskbar window. Used for recovery and clean exit.</summary>
    public static void ShowAll()
    {
        foreach (var tb in FindAll())
            if (!IsWindowVisible(tb.Hwnd))
                ShowWindow(tb.Hwnd, SW_SHOWNA);
    }

    private static void Add(List<TaskbarWindow> list, IntPtr hwnd, bool isPrimary)
    {
        GetWindowRect(hwnd, out var rect);
        list.Add(new TaskbarWindow
        {
            Hwnd      = hwnd,
            IsPrimary = isPrimary,
            Monitor   = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST),
            Rect      = rect,
        });
    }

    /// <summary>Which edge of the monitor the taskbar is docked to.</summary>
    public static TaskbarEdge DetectEdge(WinRect taskbar, WinRect monitor)
    {
        if (taskbar.Height > taskbar.Width)
        {
            int tbCX = taskbar.Left + taskbar.Width / 2;
            int mCX  = monitor.Left + monitor.Width / 2;
            return tbCX < mCX ? TaskbarEdge.Left : TaskbarEdge.Right;
        }
        int tbCY = taskbar.Top + taskbar.Height / 2;
        int mCY  = monitor.Top + monitor.Height / 2;
        return tbCY < mCY ? TaskbarEdge.Top : TaskbarEdge.Bottom;
    }

    /// <summary>
    /// How many pixels of the monitor the taskbar covers on its edge. Returns 0 when
    /// the taskbar is parked off-screen (which is what global auto-hide does).
    /// </summary>
    public static int Thickness(WinRect taskbar, WinRect monitor, TaskbarEdge edge)
    {
        var overlap = WinRect.Intersect(taskbar, monitor);
        if (overlap.IsEmpty) return 0;
        return edge is TaskbarEdge.Top or TaskbarEdge.Bottom ? overlap.Height : overlap.Width;
    }

    /// <summary>The monitor rect minus the taskbar strip: the work area Explorer would set.</summary>
    public static WinRect WorkAreaWithTaskbar(WinRect monitor, TaskbarEdge edge, int thickness)
    {
        var r = monitor;
        switch (edge)
        {
            case TaskbarEdge.Bottom: r.Bottom -= thickness; break;
            case TaskbarEdge.Top:    r.Top    += thickness; break;
            case TaskbarEdge.Left:   r.Left   += thickness; break;
            case TaskbarEdge.Right:  r.Right  -= thickness; break;
        }
        return r;
    }
}
