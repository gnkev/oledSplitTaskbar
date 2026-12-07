using System.Runtime.InteropServices;
using static OledSplitTaskbar.Core.NativeMethods;

namespace OledSplitTaskbar.Core;

/// <summary>One connected display, in physical (per-monitor-DPI-aware) pixels.</summary>
public sealed class DisplayMonitor
{
    public IntPtr  Handle       { get; init; }
    /// <summary>GDI name such as \\.\DISPLAY1. NOT stable across reconnects.</summary>
    public string  GdiName      { get; init; } = "";
    /// <summary>Stable device-interface path (\\?\DISPLAY#SAM7177#...). Used to persist selections.</summary>
    public string  StableId     { get; init; } = "";
    public string  FriendlyName { get; init; } = "";
    public WinRect Bounds       { get; init; }
    public WinRect WorkArea     { get; init; }
    public bool    IsPrimary    { get; init; }

    public string Label =>
        $"{FriendlyName}  —  {Bounds.Width}×{Bounds.Height}" + (IsPrimary ? "  (Primary)" : "");

    public override string ToString() => $"{GdiName} '{FriendlyName}' {Bounds} work={WorkArea} id={StableId}";
}

/// <summary>Enumerates monitors and resolves a stable ID + friendly name for each.</summary>
internal static class DisplayInfo
{
    /// <summary>All connected monitors, primary first, then left-to-right.</summary>
    public static List<DisplayMonitor> GetAll()
    {
        var targets = QueryTargetsByGdiName();
        var list    = new List<DisplayMonitor>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr hMonitor, IntPtr hdc, ref WinRect rcClip, IntPtr data) =>
            {
                var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
                if (!GetMonitorInfoEx(hMonitor, ref info)) return true;

                string gdi = info.szDevice ?? "";
                targets.TryGetValue(gdi, out var t);

                string id   = t.Path ?? "";
                string name = t.Name ?? "";
                if (string.IsNullOrEmpty(id))
                    (id, name) = FallbackIdentity(gdi, name);

                if (string.IsNullOrEmpty(name))
                    name = gdi.Replace(@"\\.\", "");

                list.Add(new DisplayMonitor
                {
                    Handle       = hMonitor,
                    GdiName      = gdi,
                    StableId     = Normalize(string.IsNullOrEmpty(id) ? gdi : id),
                    FriendlyName = name,
                    Bounds       = info.rcMonitor,
                    WorkArea     = info.rcWork,
                    IsPrimary    = (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                });
                return true;
            }, IntPtr.Zero);

        return list
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .ToList();
    }

    private static string Normalize(string id) => id.Trim().ToUpperInvariant();

    /// <summary>
    /// Uses QueryDisplayConfig to map each active GDI source name (\\.\DISPLAYn) to the
    /// target monitor's device path and EDID friendly name.
    /// </summary>
    private static Dictionary<string, (string Path, string Name)> QueryTargetsByGdiName()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0)
                return result;

            var paths = new DISPLAYCONFIG_PATH_INFO[np];
            var modes = new DISPLAYCONFIG_MODE_INFO[nm];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0)
                return result;

            for (int i = 0; i < np; i++)
            {
                var p = paths[i];

                var src = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                src.header.type      = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                src.header.size      = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                src.header.adapterId = p.sourceInfo.adapterId;
                src.header.id        = p.sourceInfo.id;
                if (DisplayConfigGetDeviceInfo(ref src) != 0) continue;

                var tgt = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                tgt.header.type      = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                tgt.header.size      = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                tgt.header.adapterId = p.targetInfo.adapterId;
                tgt.header.id        = p.targetInfo.id;
                if (DisplayConfigGetDeviceInfo(ref tgt) != 0) continue;

                // With cloned displays several targets share one source; keep the first.
                if (!result.ContainsKey(src.viewGdiDeviceName))
                    result[src.viewGdiDeviceName] = (tgt.monitorDevicePath ?? "", tgt.monitorFriendlyDeviceName ?? "");
            }
        }
        catch (Exception ex)
        {
            Log.Error("QueryDisplayConfig failed", ex);
        }
        return result;
    }

    /// <summary>Fallback: EnumDisplayDevices with EDD_GET_DEVICE_INTERFACE_NAME.</summary>
    private static (string Id, string Name) FallbackIdentity(string gdiName, string name)
    {
        try
        {
            var dd = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (EnumDisplayDevices(gdiName, 0, ref dd, EDD_GET_DEVICE_INTERFACE_NAME))
                return (dd.DeviceID ?? "", string.IsNullOrEmpty(name) ? dd.DeviceString ?? "" : name);
        }
        catch (Exception ex)
        {
            Log.Error("EnumDisplayDevices failed", ex);
        }
        return ("", name);
    }
}
