using System.Runtime.InteropServices;

namespace OledSplitTaskbar.Core;

// ──────────────────────────────────────────────────────────────────────────────
// Public Win32 value types used by the public API surface (MonitorInfo, etc.)
// ──────────────────────────────────────────────────────────────────────────────

[StructLayout(LayoutKind.Sequential)]
public struct WinPoint
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
public struct WinRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;

    public int Width  => Right  - Left;
    public int Height => Bottom - Top;

    public bool Contains(WinPoint p) =>
        p.X >= Left && p.X < Right &&
        p.Y >= Top  && p.Y < Bottom;

    public bool SameAs(WinRect o) =>
        Left == o.Left && Top == o.Top && Right == o.Right && Bottom == o.Bottom;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static WinRect Intersect(WinRect a, WinRect b) => new()
    {
        Left   = Math.Max(a.Left, b.Left),
        Top    = Math.Max(a.Top, b.Top),
        Right  = Math.Min(a.Right, b.Right),
        Bottom = Math.Min(a.Bottom, b.Bottom),
    };

    public override string ToString() =>
        $"{{L={Left} T={Top} R={Right} B={Bottom}  {Width}×{Height}}}";
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
public struct WinMonitorInfo
{
    public uint    cbSize;
    public WinRect rcMonitor;
    public WinRect rcWork;
    public uint    dwFlags;
}
