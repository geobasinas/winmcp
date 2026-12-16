using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinMcp.Native;

[ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopManager
{
    [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
    [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
    [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
}

[ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
internal class VirtualDesktopManagerClass { }

public sealed record DesktopInfo(int Index, Guid Id, string Name, bool Current);

/// <summary>Virtual desktop information via the documented IVirtualDesktopManager plus the shell's registry state for names/order.</summary>
public static class VirtualDesktops
{
    [ThreadStatic] private static IVirtualDesktopManager? _mgr;

    private static IVirtualDesktopManager? Mgr
    {
        get
        {
            if (_mgr != null) return _mgr;
            try { _mgr = (IVirtualDesktopManager)new VirtualDesktopManagerClass(); } catch { _mgr = null; }
            return _mgr;
        }
    }

    public static bool IsOnOtherDesktop(IntPtr hwnd)
    {
        var m = Mgr;
        if (m == null) return false;
        return m.IsWindowOnCurrentVirtualDesktop(hwnd, out bool cur) == 0 && !cur && m.GetWindowDesktopId(hwnd, out var id) == 0 && id != Guid.Empty;
    }

    public static Guid? DesktopOf(IntPtr hwnd)
    {
        var m = Mgr;
        if (m == null) return null;
        return m.GetWindowDesktopId(hwnd, out var id) == 0 && id != Guid.Empty ? id : null;
    }

    public static bool MoveTo(IntPtr hwnd, Guid desktop)
    {
        var m = Mgr;
        return m != null && m.MoveWindowToDesktop(hwnd, ref desktop) == 0;
    }

    public static List<DesktopInfo> List()
    {
        var list = new List<DesktopInfo>();
        try
        {
            const string basePath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
            using var k = Registry.CurrentUser.OpenSubKey(basePath);
            if (k?.GetValue("VirtualDesktopIDs") is not byte[] ids || ids.Length < 16)
            {
                list.Add(new DesktopInfo(1, Guid.Empty, "Desktop 1", true));
                return list;
            }
            Guid current = Guid.Empty;
            if (k.GetValue("CurrentVirtualDesktop") is byte[] cur && cur.Length == 16) current = new Guid(cur);
            else
            {
                using var sess = Registry.CurrentUser.OpenSubKey(basePath.Replace("Explorer\\VirtualDesktops", $"Explorer\\SessionInfo\\{System.Diagnostics.Process.GetCurrentProcess().SessionId}\\VirtualDesktops"));
                if (sess?.GetValue("CurrentVirtualDesktop") is byte[] c2 && c2.Length == 16) current = new Guid(c2);
            }
            for (int i = 0; i + 16 <= ids.Length; i += 16)
            {
                var g = new Guid(ids.AsSpan(i, 16));
                using var dk = Registry.CurrentUser.OpenSubKey($@"{basePath}\Desktops\{g:B}");
                var name = dk?.GetValue("Name") as string;
                list.Add(new DesktopInfo(i / 16 + 1, g, string.IsNullOrEmpty(name) ? $"Desktop {i / 16 + 1}" : name, g == current));
            }
        }
        catch { }
        if (list.Count == 0) list.Add(new DesktopInfo(1, Guid.Empty, "Desktop 1", true));
        return list;
    }
}
