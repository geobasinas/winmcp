using System.Runtime.InteropServices;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Automation;

[ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IAccessibleNative
{
    [return: MarshalAs(UnmanagedType.IDispatch)] object get_accParent();
    int get_accChildCount();
    [return: MarshalAs(UnmanagedType.IDispatch)] object get_accChild(object varChild);
    [return: MarshalAs(UnmanagedType.BStr)] string get_accName(object varChild);
    [return: MarshalAs(UnmanagedType.BStr)] string get_accValue(object varChild);
    [return: MarshalAs(UnmanagedType.BStr)] string get_accDescription(object varChild);
    object get_accRole(object varChild);
    object get_accState(object varChild);
    [return: MarshalAs(UnmanagedType.BStr)] string get_accHelp(object varChild);
    int get_accHelpTopic([MarshalAs(UnmanagedType.BStr)] out string helpFile, object varChild);
    [return: MarshalAs(UnmanagedType.BStr)] string get_accKeyboardShortcut(object varChild);
    object get_accFocus();
    object get_accSelection();
    [return: MarshalAs(UnmanagedType.BStr)] string get_accDefaultAction(object varChild);
    void accSelect(int flags, object varChild);
    void accLocation(out int left, out int top, out int width, out int height, object varChild);
    object accNavigate(int dir, object start);
    object accHitTest(int x, int y);
    void accDoDefaultAction(object varChild);
    void put_accName(object varChild, [MarshalAs(UnmanagedType.BStr)] string name);
    void put_accValue(object varChild, [MarshalAs(UnmanagedType.BStr)] string value);
}

[ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IServiceProvider
{
    [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj);
}

/// <summary>IAccessible2 (only the members we call; earlier vtable slots are placeholders).</summary>
[ComImport, Guid("E89F726E-C4F4-4c19-BB19-B647D7FA8478"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAccessible2
{
    // IDispatch (4)
    void _d1(); void _d2(); void _d3(); void _d4();
    // IAccessible (21)
    void _a1(); void _a2(); void _a3(); void _a4(); void _a5(); void _a6(); void _a7(); void _a8(); void _a9(); void _a10(); void _a11();
    void _a12(); void _a13(); void _a14(); void _a15(); void _a16(); void _a17(); void _a18(); void _a19(); void _a20(); void _a21();
    // IAccessible2
    [PreserveSig] int get_nRelations(out int n);
    void _r1(); void _r2();
    [PreserveSig] int role(out int role);
    [PreserveSig] int scrollTo(int scrollType);
    void _s2(); void _g1(); void _st(); void _e1(); void _e2(); void _e3(); void _e4(); void _e5();
    [PreserveSig] int get_uniqueID(out int id);
    [PreserveSig] int get_windowHandle(out IntPtr hwnd);
    [PreserveSig] int get_indexInParent(out int index);
    void _locale();
    [PreserveSig] int get_attributes([MarshalAs(UnmanagedType.BStr)] out string attributes);
}

/// <summary>A reference to an MSAA/IAccessible2 element: an accessible object plus an optional simple child id.</summary>
public sealed record MsaaRef(IAccessibleNative Acc, int ChildId, IntPtr Hwnd)
{
    public object Child => ChildId;
}

/// <summary>Builds RawNode trees through IAccessible/IAccessible2 — the fallback for Firefox and other non-UIA content.</summary>
public static class MsaaTree
{
    private static readonly Guid IID_IAccessible = new("618736E0-3C3D-11CF-810C-00AA00389B71");
    private static readonly Guid IID_IAccessible2 = new("E89F726E-C4F4-4c19-BB19-B647D7FA8478");
    private const int IA2_ROLE_HEADING = 0x414, IA2_ROLE_PARAGRAPH = 0x41E, IA2_ROLE_SECTION = 0x424, IA2_ROLE_LANDMARK = 0x42D, IA2_ROLE_FORM = 0x410, IA2_ROLE_TOGGLE_BUTTON = 0x42A, IA2_ROLE_LABEL = 0x419;

    public static IAccessibleNative? FromWindow(IntPtr hwnd, int objId = Win32.OBJID_CLIENT)
    {
        var iid = IID_IAccessible;
        return Win32.AccessibleObjectFromWindow(hwnd, objId, ref iid, out var o) == 0 ? o as IAccessibleNative : null;
    }

    public static RawNode Build(IAccessibleNative root, IntPtr hwnd, int maxNodes, int maxDepth = 60)
    {
        int count = 0;
        return Convert(new MsaaRef(root, 0, hwnd), ref count, maxNodes, 0, maxDepth);
    }

    private static RawNode Convert(MsaaRef r, ref int count, int maxNodes, int depth, int maxDepth)
    {
        var n = Describe(r);
        count++;
        if (r.ChildId != 0 || depth >= maxDepth || count >= maxNodes) return n;
        if (n.Has(NodeStates.Offscreen) && n.ControlType != ControlTypes.Document && depth > 0 && n.Bounds.IsEmpty) return n;
        int childCount;
        try { childCount = r.Acc.get_accChildCount(); } catch { return n; }
        if (childCount <= 0) return n;
        var kids = new object?[Math.Min(childCount, 2000)];
        int got;
        try { if (Win32.AccessibleChildren(r.Acc, 0, kids.Length, kids, out got) < 0) return n; } catch { return n; }
        for (int i = 0; i < got && count < maxNodes; i++)
        {
            MsaaRef? cr = kids[i] switch
            {
                IAccessibleNative a => new MsaaRef(a, 0, r.Hwnd),
                int id => new MsaaRef(r.Acc, id, r.Hwnd),
                _ => null,
            };
            if (cr != null) n.Children.Add(Convert(cr, ref count, maxNodes, depth + 1, maxDepth));
        }
        return n;
    }

    public static RawNode Describe(MsaaRef r)
    {
        var n = new RawNode { Native = r, Hwnd = r.Hwnd };
        var acc = r.Acc;
        object child = r.ChildId;
        int role = 0; string? roleStr = null;
        try { var ro = acc.get_accRole(child); if (ro is int ri) role = ri; else roleStr = ro as string; } catch { }
        int state = 0;
        try { if (acc.get_accState(child) is int si) state = si; } catch { }
        try { n.Name = acc.get_accName(child); } catch { }
        try { n.Value = acc.get_accValue(child); } catch { }
        try { acc.accLocation(out int l, out int t, out int w, out int h, child); n.Bounds = new Box(l, t, w, h); } catch { }
        string? defAction = null;
        try { defAction = acc.get_accDefaultAction(child); } catch { }

        int ia2Role = 0;
        if (r.ChildId == 0 && acc is IServiceProvider sp)
        {
            try
            {
                var svc = IID_IAccessible; var iid = IID_IAccessible2;
                if (sp.QueryService(ref svc, ref iid, out var p) == 0 && p != IntPtr.Zero)
                {
                    var ia2 = (IAccessible2)Marshal.GetObjectForIUnknown(p);
                    Marshal.Release(p);
                    if (ia2.role(out int rr) == 0) ia2Role = rr;
                    if (ia2.get_uniqueID(out int uid) == 0) n.Key = $"a{r.Hwnd.ToInt64():X}.{uid}";
                    if (ia2.get_attributes(out var attrs) == 0 && attrs != null)
                    {
                        var lvl = Attr(attrs, "level");
                        if (ia2Role == IA2_ROLE_HEADING && int.TryParse(lvl, out int hl)) n.HeadingLevel = hl;
                        n.AriaRole = Attr(attrs, "xml-roles") ?? Attr(attrs, "tag");
                    }
                }
            }
            catch { }
        }
        if (roleStr != null && roleStr.Length == 2 && roleStr[0] == 'h' && char.IsDigit(roleStr[1])) n.HeadingLevel = roleStr[1] - '0';
        if (ia2Role == IA2_ROLE_HEADING && n.HeadingLevel == 0) n.HeadingLevel = 2;

        bool editable = (state & 0x40) == 0 && (state & 0x100000) != 0; // !READONLY && FOCUSABLE
        n.ControlType = ia2Role switch
        {
            IA2_ROLE_HEADING => ControlTypes.Text,
            IA2_ROLE_PARAGRAPH or IA2_ROLE_SECTION or IA2_ROLE_LANDMARK or IA2_ROLE_FORM => ControlTypes.Group,
            IA2_ROLE_TOGGLE_BUTTON => ControlTypes.Button,
            IA2_ROLE_LABEL => ControlTypes.Text,
            _ => Roles.FromMsaaRole(role, editable),
        };
        if (role == 0x0F) n.ControlType = ControlTypes.Document;

        NodeStates s = NodeStates.None;
        if ((state & 0x1) != 0) s |= NodeStates.Disabled;
        if ((state & 0x2) != 0) s |= NodeStates.Selected;
        if ((state & 0x4) != 0) s |= NodeStates.Focused;
        if ((state & 0x10) != 0 || (state & 0x8) != 0 && role is 0x2C or 0x2D) s |= NodeStates.Checked;
        if ((state & 0x20) != 0) s |= NodeStates.Mixed;
        if ((state & 0x40) != 0) s |= NodeStates.ReadOnly;
        if ((state & 0x200) != 0) s |= NodeStates.Expanded;
        if ((state & 0x400) != 0) s |= NodeStates.Collapsed;
        if ((state & 0x8000) != 0 || (state & 0x10000) != 0) s |= NodeStates.Offscreen;
        if ((state & 0x100000) != 0) s |= NodeStates.Focusable;
        if ((state & 0x20000000) != 0) s |= NodeStates.Password;
        n.States = s;

        NodeActions a = NodeActions.None;
        if (!string.IsNullOrEmpty(defAction)) a |= NodeActions.DefaultAction;
        if (role is 0x2C) a |= NodeActions.Toggle;
        if ((state & 0x200000) != 0) a |= NodeActions.Select;
        if ((state & (0x200 | 0x400)) != 0) a |= NodeActions.ExpandCollapse;
        if (n.ControlType == ControlTypes.Edit && (s & NodeStates.ReadOnly) == 0) a |= NodeActions.Keys | NodeActions.SetValue;
        n.Actions = a;
        n.Key ??= r.ChildId != 0 ? null : $"m{Marshal.GetIUnknownForObject(acc):X}";
        return n;
    }

    private static string? Attr(string attrs, string name)
    {
        foreach (var part in attrs.Split(';'))
        {
            int c = part.IndexOf(':');
            if (c > 0 && part[..c].Trim() == name) return part[(c + 1)..].Replace("\\", "");
        }
        return null;
    }
}

public sealed class MsaaBackend : IElementBackend
{
    public static readonly MsaaBackend Instance = new();

    public ElementProbe? Probe(object native)
    {
        if (native is not MsaaRef r) return null;
        try
        {
            var n = MsaaTree.Describe(r);
            if (n.ControlType == ControlTypes.Custom && n.Name == null && n.Bounds.IsEmpty) return null;
            return new ElementProbe(null, n.ControlType, Text.Clean(n.Name), n.Bounds, n.Has(NodeStates.Offscreen));
        }
        catch { return null; }
    }

    public IReadOnlyList<(object Native, ElementProbe Probe)> FindCandidates(ElementRecord rec) => Array.Empty<(object, ElementProbe)>();
    public bool WindowAlive(IntPtr hwnd) => Win32.IsWindow(hwnd);
}

/// <summary>Dispatches identity checks to the backend that produced the element.</summary>
public sealed class CompositeBackend : IElementBackend
{
    public static readonly CompositeBackend Instance = new();
    public ElementProbe? Probe(object native) => native is MsaaRef ? MsaaBackend.Instance.Probe(native) : UiaBackend.Instance.Probe(native);
    public IReadOnlyList<(object Native, ElementProbe Probe)> FindCandidates(ElementRecord rec) =>
        rec.Native is MsaaRef ? MsaaBackend.Instance.FindCandidates(rec) : UiaBackend.Instance.FindCandidates(rec);
    public bool WindowAlive(IntPtr hwnd) => Win32.IsWindow(hwnd);
}
