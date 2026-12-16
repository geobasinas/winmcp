using System.Runtime.InteropServices;
using WinMcp.Util;

namespace WinMcp.Sys;

public sealed record StartApp(string Name, string ParsingName);

/// <summary>Enumerates the Start Menu app list (shell:AppsFolder) with localized display names via the shell namespace.</summary>
public static class StartMenu
{
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IShellItem rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumShellItems ppenum);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    private const uint SIGDN_NORMALDISPLAY = 0, SIGDN_PARENTRELATIVEPARSING = 0x80018001;
    private static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid IID_IEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");

    private static List<StartApp>? _cache;
    private static long _cacheAt;

    public static List<StartApp> List()
    {
        if (_cache != null && Environment.TickCount64 - _cacheAt < 60_000) return _cache;
        // Shell namespace objects want an STA.
        List<StartApp>? result = null;
        Exception? err = null;
        var th = new Thread(() => { try { result = Enumerate(); } catch (Exception e) { err = e; } });
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        th.Join(15000);
        if (result == null) throw new ToolError(ErrorCodes.Failed, "Could not read the Start Menu app list: " + (err?.Message ?? "timeout"));
        _cacheAt = Environment.TickCount64;
        return _cache = result;
    }

    private static List<StartApp> Enumerate()
    {
        var list = new List<StartApp>();
        var iid = IID_IShellItem;
        SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iid, out var folder);
        var bhid = BHID_EnumItems; var iidEnum = IID_IEnumShellItems;
        Marshal.ThrowExceptionForHR(folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out var pEnum));
        var en = (IEnumShellItems)Marshal.GetObjectForIUnknown(pEnum);
        Marshal.Release(pEnum);
        while (en.Next(1, out var item, out var fetched) == 0 && fetched == 1)
        {
            var name = Name(item, SIGDN_NORMALDISPLAY);
            var parsing = Name(item, SIGDN_PARENTRELATIVEPARSING);
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(parsing)) list.Add(new StartApp(name, parsing));
            Marshal.ReleaseComObject(item);
        }
        return list;
    }

    private static string Name(IShellItem item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out var p) != 0 || p == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUni(p) ?? ""; } finally { Marshal.FreeCoTaskMem(p); }
    }

    /// <summary>Best match by folded (accent/case-insensitive) name: exact, prefix, word prefix, substring.</summary>
    public static List<StartApp> Search(string query, int max = 10)
    {
        var q = Text.Fold(query);
        var scored = new List<(StartApp App, int Score)>();
        foreach (var a in List())
        {
            var n = Text.Fold(a.Name);
            int s = n == q ? 0 : n.StartsWith(q) ? 1 : n.Split(' ', '-', '(').Any(w => w.StartsWith(q)) ? 2 : n.Contains(q) ? 3
                : Text.Fold(a.ParsingName).Contains(q.Replace(" ", "")) ? 4 : -1;
            if (s >= 0) scored.Add((a, s));
        }
        return scored.OrderBy(x => x.Score).ThenBy(x => x.App.Name.Length).Take(max).Select(x => x.App).ToList();
    }
}
