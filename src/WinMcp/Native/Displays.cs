using System.Runtime.InteropServices;
using WinMcp.Automation;

namespace WinMcp.Native;

public sealed record MonitorInfo(int Index, IntPtr Handle, string Device, string Name, Box Bounds, Box WorkArea, bool Primary, int Dpi, int ScalePercent, int RefreshHz);

public static class Displays
{
    public static List<MonitorInfo> List()
    {
        var raw = new List<(IntPtr h, MONITORINFOEX mi)>();
        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hm, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (Win32.GetMonitorInfo(hm, ref mi)) raw.Add((hm, mi));
            return true;
        }, IntPtr.Zero);
        var ordered = raw.OrderByDescending(r => (r.mi.dwFlags & 1) != 0).ThenBy(r => r.mi.rcMonitor.Left).ThenBy(r => r.mi.rcMonitor.Top).ToList();
        var list = new List<MonitorInfo>();
        int i = 1;
        foreach (var (h, mi) in ordered)
        {
            int dpi = 96;
            if (Win32.GetDpiForMonitor(h, 0, out uint dx, out _) == 0 && dx > 0) dpi = (int)dx;
            int hz = 0;
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (Win32.EnumDisplaySettings(mi.szDevice, -1, ref dm)) hz = dm.dmDisplayFrequency;
            string name = "";
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (Win32.EnumDisplayDevices(mi.szDevice, 0, ref dd, 0)) name = dd.DeviceString;
            var b = mi.rcMonitor; var w = mi.rcWork;
            list.Add(new MonitorInfo(i++, h, mi.szDevice, name, Box.FromLTRB(b.Left, b.Top, b.Right, b.Bottom), Box.FromLTRB(w.Left, w.Top, w.Right, w.Bottom),
                (mi.dwFlags & 1) != 0, dpi, (int)Math.Round(dpi * 100.0 / 96), hz));
        }
        return list;
    }

    public static Box VirtualScreen() => new(Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN), Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN),
        Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN), Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN));

    public static MonitorInfo? ForWindow(IntPtr hwnd, List<MonitorInfo>? list = null)
    {
        var hm = Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST);
        return (list ?? List()).FirstOrDefault(m => m.Handle == hm);
    }

    public static MonitorInfo ForPoint(int x, int y, List<MonitorInfo>? list = null)
    {
        list ??= List();
        return list.FirstOrDefault(m => m.Bounds.Contains(x, y)) ?? list.First(m => m.Primary);
    }
}
