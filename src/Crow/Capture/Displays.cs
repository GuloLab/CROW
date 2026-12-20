using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;

namespace Crow.Capture;

/// <param name="Scale">1,5 pour une échelle de 150 %.</param>
/// <param name="SdrWhite">Blanc SDR en unités scRGB (1 = 80 nits) ; n'a de sens qu'en HDR.</param>
public sealed record Display(nint Handle, string Name, PixelRect Bounds, double Scale, bool IsHdr, float SdrWhite);

public static unsafe class Displays
{
    /// <summary>État actuel des écrans, relu à chaque appel : le blanc SDR change sans que Windows prévienne.</summary>
    public static IReadOnlyList<Display> All()
    {
        var color = Colors();
        var list = new List<Display>();
        PInvoke.EnumDisplayMonitors(default, null, (monitor, _, _, _) =>
        {
            if (Info(monitor) is not { } info) return true; // débranché pendant l'énumération
            PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out uint dpi, out _).ThrowOnFailure();
            var (hdr, white) = color.GetValueOrDefault(info.Name, (false, 1));
            list.Add(new((nint)monitor.Value, info.Name, info.Bounds, dpi / 96.0, hdr, white));
            return true;
        }, default);
        return list;
    }

    /// <summary>Écran du pointeur.</summary>
    public static Display UnderPointer()
    {
        PInvoke.GetCursorPos(out var mouse);
        var all = All();
        return all.FirstOrDefault(d => d.Bounds.Contains(mouse.X, mouse.Y)) ?? all[0];
    }

    /// <summary>Poignée de l'écran où se trouve l'essentiel de cette fenêtre.</summary>
    public static nint Of(nint window) => (nint)PInvoke.MonitorFromWindow(new((void*)window), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST).Value;

    /// <summary>Écran de cette fenêtre sans la barre des tâches, ou null s'il vient d'être débranché.</summary>
    public static PixelRect? WorkArea(nint window)
    {
        MONITORINFO info = new() { cbSize = (uint)sizeof(MONITORINFO) };
        if (!PInvoke.GetMonitorInfo(new HMONITOR((void*)Of(window)), &info)) return null;
        return PixelRect.FromEdges(info.rcWork.left, info.rcWork.top, info.rcWork.right, info.rcWork.bottom);
    }

    /// <summary>Faux si l'écran a été débranché, déplacé ou redimensionné depuis sa lecture.</summary>
    public static bool IsCurrent(Display d) => Info(new((void*)d.Handle)) is { } info && info.Bounds == d.Bounds;

    static (string Name, PixelRect Bounds)? Info(HMONITOR monitor)
    {
        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (!PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info)) return null;
        RECT r = info.monitorInfo.rcMonitor;
        return (info.szDevice.ToString(), PixelRect.FromEdges(r.left, r.top, r.right, r.bottom));
    }

    static Dictionary<string, (bool Hdr, float White)> Colors()
    {
        var found = new Dictionary<string, (bool, float)>();
        DISPLAYCONFIG_PATH_INFO[] paths;
        uint count;
        WIN32_ERROR result;
        do // la configuration peut changer entre les deux appels
        {
            if (PInvoke.GetDisplayConfigBufferSizes(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out count, out uint modeCount) != WIN32_ERROR.ERROR_SUCCESS) return found;
            paths = new DISPLAYCONFIG_PATH_INFO[count];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            fixed (DISPLAYCONFIG_PATH_INFO* p = paths) fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
                result = PInvoke.QueryDisplayConfig(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, &count, p, &modeCount, m, null);
        } while (result == WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER);
        if (result != WIN32_ERROR.ERROR_SUCCESS) return found;

        foreach (ref var path in paths.AsSpan(0, (int)count))
        {
            DISPLAYCONFIG_SOURCE_DEVICE_NAME name = default;
            name.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME), adapterId = path.sourceInfo.adapterId, id = path.sourceInfo.id };
            if (PInvoke.DisplayConfigGetDeviceInfo(&name.header) != 0) continue;

            DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 mode = default;
            mode.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, size = (uint)sizeof(DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2), adapterId = path.targetInfo.adapterId, id = path.targetInfo.id };
            bool hdr = PInvoke.DisplayConfigGetDeviceInfo(&mode.header) == 0 && mode.activeColorMode == DISPLAYCONFIG_ADVANCED_COLOR_MODE.DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR;

            DISPLAYCONFIG_SDR_WHITE_LEVEL white = default;
            white.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, size = (uint)sizeof(DISPLAYCONFIG_SDR_WHITE_LEVEL), adapterId = path.targetInfo.adapterId, id = path.targetInfo.id };
            bool known = PInvoke.DisplayConfigGetDeviceInfo(&white.header) == 0 && white.SDRWhiteLevel > 0;
            found.TryAdd(name.viewGdiDeviceName.ToString(), (hdr, known ? white.SDRWhiteLevel / 1000f : 1));
        }
        return found;
    }
}
