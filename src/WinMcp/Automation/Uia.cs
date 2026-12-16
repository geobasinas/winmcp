using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Automation;

public static class P
{
    public const int RuntimeId = 30000, BoundingRectangle = 30001, ProcessId = 30002, ControlType = 30003, Name = 30005,
        HasKeyboardFocus = 30008, IsKeyboardFocusable = 30009, IsEnabled = 30010, AutomationId = 30011, ClassName = 30012,
        IsPassword = 30019, NativeWindowHandle = 30020, IsOffscreen = 30022, FrameworkId = 30024, IsRequiredForForm = 30025,
        IsExpandCollapseAvailable = 30028, IsInvokeAvailable = 30031, IsRangeValueAvailable = 30033, IsScrollAvailable = 30034,
        IsScrollItemAvailable = 30035, IsSelectionItemAvailable = 30036, IsSelectionAvailable = 30037, IsTextAvailable = 30040,
        IsToggleAvailable = 30041, IsValueAvailable = 30043, IsWindowAvailable = 30044, ValueValue = 30045, ValueIsReadOnly = 30046,
        RangeValueValue = 30047, ScrollVerticalPercent = 30057, ScrollVerticallyScrollable = 30058, ScrollHorizontalPercent = 30053,
        ScrollHorizontallyScrollable = 30054, ExpandCollapseState = 30070, WindowIsModal = 30077, SelectionItemIsSelected = 30079,
        ToggleState = 30086, IsLegacyIAccessibleAvailable = 30090, LegacyDefaultAction = 30100, AriaRole = 30101, HeadingLevel = 30173;
}

public static class PatternIds
{
    public const int Invoke = 10000, Selection = 10001, Value = 10002, RangeValue = 10003, Scroll = 10004, ExpandCollapse = 10005,
        Window = 10009, SelectionItem = 10010, Text = 10014, Toggle = 10015, Transform = 10016, ScrollItem = 10017, LegacyIAccessible = 10018;
}

public static class EventIds
{
    public const int StructureChanged = 20002, PropertyChanged = 20004, FocusChanged = 20005, WindowOpened = 20016, WindowClosed = 20017,
        MenuOpened = 20003, Invoked = 20009, TextChanged = 20015, LiveRegionChanged = 20024;
}

/// <summary>Shared UIA objects. Must only be touched on <see cref="UiaThread"/>.</summary>
public static class Uia
{
    private static IUIAutomation? _automation;
    private static IUIAutomationCacheRequest? _tree, _probe;
    private static object? _notSupported;

    public static IUIAutomation A
    {
        get
        {
            if (_automation != null) return _automation;
            IUIAutomation a;
            try { a = new CUIAutomation8(); } catch { a = new CUIAutomation(); }
            if (a is IUIAutomation2 a2)
            {
                try { a2.ConnectionTimeout = 2000; a2.TransactionTimeout = 6000; } catch { }
            }
            _notSupported = a.ReservedNotSupportedValue;
            _automation = a;
            return a;
        }
    }

    public static readonly int[] TreeProps =
    {
        P.RuntimeId, P.BoundingRectangle, P.ControlType, P.Name, P.HasKeyboardFocus, P.IsKeyboardFocusable, P.IsEnabled, P.AutomationId,
        P.ClassName, P.IsPassword, P.NativeWindowHandle, P.IsOffscreen, P.FrameworkId, P.IsRequiredForForm,
        P.IsExpandCollapseAvailable, P.IsInvokeAvailable, P.IsRangeValueAvailable, P.IsScrollAvailable, P.IsScrollItemAvailable,
        P.IsSelectionItemAvailable, P.IsSelectionAvailable, P.IsTextAvailable, P.IsToggleAvailable, P.IsValueAvailable, P.IsWindowAvailable,
        P.ValueValue, P.ValueIsReadOnly, P.RangeValueValue, P.ScrollVerticalPercent, P.ScrollVerticallyScrollable,
        P.ExpandCollapseState, P.WindowIsModal, P.SelectionItemIsSelected, P.ToggleState, P.AriaRole, P.HeadingLevel,
    };

    /// <summary>Cache request that fetches a whole subtree (control view) with every property the snapshot needs in one call.</summary>
    public static IUIAutomationCacheRequest TreeRequest
    {
        get
        {
            if (_tree != null) return _tree;
            var r = A.CreateCacheRequest();
            foreach (var p in TreeProps) r.AddProperty(p);
            r.TreeScope = TreeScope.TreeScope_Subtree;
            r.TreeFilter = A.ControlViewCondition;
            r.AutomationElementMode = AutomationElementMode.AutomationElementMode_Full;
            return _tree = r;
        }
    }

    public static IUIAutomationCacheRequest ProbeRequest
    {
        get
        {
            if (_probe != null) return _probe;
            var r = A.CreateCacheRequest();
            foreach (var p in new[] { P.RuntimeId, P.ControlType, P.Name, P.BoundingRectangle, P.IsOffscreen, P.IsEnabled, P.NativeWindowHandle })
                r.AddProperty(p);
            r.TreeScope = TreeScope.TreeScope_Element;
            r.AutomationElementMode = AutomationElementMode.AutomationElementMode_Full;
            return _probe = r;
        }
    }

    public static bool IsNotSupported(object? v) => v == null || ReferenceEquals(v, _notSupported) || (v is int i && i == 0 && false);

    public static object? Cached(IUIAutomationElement e, int prop)
    {
        try
        {
            var v = e.GetCachedPropertyValue(prop);
            return IsNotSupported(v) ? null : v;
        }
        catch { return null; }
    }

    public static bool CachedBool(IUIAutomationElement e, int prop) => Cached(e, prop) is bool b ? b : Cached(e, prop) is int i && i != 0;
    public static int CachedInt(IUIAutomationElement e, int prop, int def = 0) => Cached(e, prop) is int i ? i : def;
    public static string? CachedString(IUIAutomationElement e, int prop) => Cached(e, prop) as string;

    public static string? KeyOf(object? runtimeId) => runtimeId is int[] a && a.Length > 0 ? "u" + string.Join(".", a) : null;

    public static bool IsElementGone(Exception e) => e is COMException ce && (uint)ce.HResult is 0x80040201 or 0x80131505 or 0x800706BA or 0x80070005 or 0x80004005 or 0x8001010E
                                                      || e is InvalidCastException || e is NullReferenceException;

    public static IUIAutomationElement FromHandle(IntPtr hwnd) => A.ElementFromHandle(hwnd);

    public static IUIAutomationElement? Focused()
    {
        try { return A.GetFocusedElement(); } catch { return null; }
    }
}

/// <summary>Converts cached UIA elements into <see cref="RawNode"/> trees.</summary>
public static class UiaTreeBuilder
{
    public static RawNode Build(IUIAutomationElement cachedRoot, int maxRaw = 15000)
    {
        int count = 0;
        return Convert(cachedRoot, ref count, maxRaw);
    }

    public static RawNode Convert(IUIAutomationElement e, ref int count, int maxRaw)
    {
        var n = FromCached(e);
        count++;
        IUIAutomationElementArray? kids = null;
        try { kids = e.GetCachedChildren(); } catch { }
        if (kids != null)
        {
            int len = kids.Length;
            for (int i = 0; i < len && count < maxRaw; i++)
            {
                IUIAutomationElement? c = null;
                try { c = kids.GetElement(i); } catch { }
                if (c != null) n.Children.Add(Convert(c, ref count, maxRaw));
            }
        }
        return n;
    }

    public static RawNode FromCached(IUIAutomationElement e)
    {
        var n = new RawNode { Native = e };
        n.Key = Uia.KeyOf(Uia.Cached(e, P.RuntimeId));
        n.ControlType = Uia.CachedInt(e, P.ControlType, ControlTypes.Custom);
        n.Name = Uia.CachedString(e, P.Name);
        n.AutomationId = Uia.CachedString(e, P.AutomationId);
        n.ClassName = Uia.CachedString(e, P.ClassName);
        n.FrameworkId = Uia.CachedString(e, P.FrameworkId);
        n.AriaRole = Uia.CachedString(e, P.AriaRole);
        n.Bounds = Box.FromDoubles(Uia.Cached(e, P.BoundingRectangle) as double[]);
        if (Uia.Cached(e, P.NativeWindowHandle) is int h) n.Hwnd = new IntPtr(h);
        int hl = Uia.CachedInt(e, P.HeadingLevel, 0);
        if (hl > 80050 && hl <= 80059) n.HeadingLevel = hl - 80050;

        NodeStates s = NodeStates.None;
        if (Uia.CachedBool(e, P.HasKeyboardFocus)) s |= NodeStates.Focused;
        if (Uia.Cached(e, P.IsEnabled) is bool en && !en) s |= NodeStates.Disabled;
        if (Uia.CachedBool(e, P.IsOffscreen)) s |= NodeStates.Offscreen;
        if (Uia.CachedBool(e, P.IsPassword)) s |= NodeStates.Password;
        if (Uia.CachedBool(e, P.IsRequiredForForm)) s |= NodeStates.Required;
        if (Uia.CachedBool(e, P.IsKeyboardFocusable)) s |= NodeStates.Focusable;
        if (Uia.CachedBool(e, P.WindowIsModal)) s |= NodeStates.Modal;

        NodeActions a = NodeActions.None;
        if (Uia.CachedBool(e, P.IsInvokeAvailable)) a |= NodeActions.Invoke;
        if (Uia.CachedBool(e, P.IsToggleAvailable))
        {
            a |= NodeActions.Toggle;
            int ts = Uia.CachedInt(e, P.ToggleState, 0);
            if (ts == 1) s |= NodeStates.Checked; else if (ts == 2) s |= NodeStates.Mixed;
        }
        if (Uia.CachedBool(e, P.IsSelectionItemAvailable))
        {
            a |= NodeActions.Select;
            if (Uia.CachedBool(e, P.SelectionItemIsSelected)) s |= NodeStates.Selected;
        }
        if (Uia.CachedBool(e, P.IsExpandCollapseAvailable))
        {
            int st = Uia.CachedInt(e, P.ExpandCollapseState, 3);
            if (st != 3) a |= NodeActions.ExpandCollapse;
            if (st == 0) s |= NodeStates.Collapsed; else if (st is 1 or 2) s |= NodeStates.Expanded;
        }
        if (Uia.CachedBool(e, P.IsValueAvailable))
        {
            a |= NodeActions.SetValue;
            n.Value = Uia.CachedString(e, P.ValueValue);
            if (Uia.CachedBool(e, P.ValueIsReadOnly)) s |= NodeStates.ReadOnly;
        }
        if (Uia.CachedBool(e, P.IsRangeValueAvailable))
        {
            a |= NodeActions.Range;
            if (Uia.Cached(e, P.RangeValueValue) is double d && n.Value == null) n.Value = d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }
        if (Uia.CachedBool(e, P.IsScrollAvailable) && Uia.CachedBool(e, P.ScrollVerticallyScrollable))
        {
            a |= NodeActions.Scroll;
            if (Uia.Cached(e, P.ScrollVerticalPercent) is double v && v >= 0) n.ScrollV = v;
        }
        if (Uia.CachedBool(e, P.IsScrollItemAvailable)) a |= NodeActions.ScrollIntoView;
        if (Uia.CachedBool(e, P.IsSelectionAvailable)) a |= NodeActions.SelectionContainer;
        if (Uia.CachedBool(e, P.IsWindowAvailable)) a |= NodeActions.Window;
        if (Uia.CachedBool(e, P.IsTextAvailable))
        {
            a |= NodeActions.Text;
            if ((n.ControlType is ControlTypes.Edit or ControlTypes.Document) && (s & NodeStates.Focusable) != 0 && (a & NodeActions.SetValue) == 0)
                a |= NodeActions.Keys;
        }
        if (n.ControlType == ControlTypes.Edit && (a & (NodeActions.SetValue | NodeActions.Keys)) == 0 && (s & NodeStates.Focusable) != 0)
            a |= NodeActions.Keys;
        n.States = s;
        n.Actions = a;
        return n;
    }
}

/// <summary>UIA implementation of the element identity checks used by <see cref="ElementResolver"/>.</summary>
public sealed class UiaBackend : IElementBackend
{
    public static readonly UiaBackend Instance = new();

    public ElementProbe? Probe(object native)
    {
        if (native is not IUIAutomationElement e) return null;
        try
        {
            var c = e.BuildUpdatedCache(Uia.ProbeRequest);
            return new ElementProbe(Uia.KeyOf(Uia.Cached(c, P.RuntimeId)), Uia.CachedInt(c, P.ControlType), Text.Clean(Uia.CachedString(c, P.Name)),
                Box.FromDoubles(Uia.Cached(c, P.BoundingRectangle) as double[]), Uia.CachedBool(c, P.IsOffscreen));
        }
        catch (Exception ex) when (Uia.IsElementGone(ex) || ex is COMException or UnauthorizedAccessException) { return null; }
    }

    public IReadOnlyList<(object Native, ElementProbe Probe)> FindCandidates(ElementRecord rec)
    {
        var list = new List<(object, ElementProbe)>();
        if (rec.TopHwnd == IntPtr.Zero) return list;
        try
        {
            var a = Uia.A;
            var root = a.ElementFromHandle(rec.TopHwnd);
            IUIAutomationCondition cond = a.CreateAndCondition(
                a.CreatePropertyCondition(P.ControlType, rec.ControlType),
                a.CreatePropertyCondition(P.Name, rec.Name ?? ""));
            if (!string.IsNullOrEmpty(rec.AutomationId))
                cond = a.CreateAndCondition(cond, a.CreatePropertyCondition(P.AutomationId, rec.AutomationId));
            var found = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, Uia.ProbeRequest);
            if (found == null) return list;
            for (int i = 0; i < Math.Min(found.Length, 50); i++)
            {
                var c = found.GetElement(i);
                list.Add((c, new ElementProbe(Uia.KeyOf(Uia.Cached(c, P.RuntimeId)), Uia.CachedInt(c, P.ControlType), Text.Clean(Uia.CachedString(c, P.Name)),
                    Box.FromDoubles(Uia.Cached(c, P.BoundingRectangle) as double[]), Uia.CachedBool(c, P.IsOffscreen))));
            }
        }
        catch (Exception ex) when (Uia.IsElementGone(ex) || ex is COMException or UnauthorizedAccessException) { }
        return list;
    }

    public bool WindowAlive(IntPtr hwnd) => Win32.IsWindow(hwnd);
}
