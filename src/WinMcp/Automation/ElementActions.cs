using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using WinMcp.Input;
using WinMcp.Native;
using WinMcp.Safety;
using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>A resolved, validated element ready to act on (UIA thread only).</summary>
public sealed class Target
{
    public required ElementRecord Rec { get; init; }
    public required object Native { get; init; }
    public required IntPtr Top { get; init; }
    public Box Bounds { get; set; }
    public bool Reresolved { get; init; }
    public IUIAutomationElement? U => Native as IUIAutomationElement;
    public MsaaRef? M => Native as MsaaRef;
    public string Desc => Rec.Describe();
}

/// <summary>UIA-pattern-first element actions with real-input fallbacks. All methods run on the UIA thread.</summary>
public static class ElementActions
{
    private static Snapshotter S => Snapshotter.Instance;

    public static Target Resolve(int id)
    {
        var rec = S.Registry.Get(id);
        var res = ElementResolver.Resolve(rec, CompositeBackend.Instance, S.Registry);
        var t = new Target { Rec = rec, Native = res.Native, Top = rec.TopHwnd, Bounds = res.Probe.Bounds, Reresolved = res.Reresolved };
        Integrity.EnsureCanControl(t.Top);
        return t;
    }

    public static Target Resolve(string id) => Resolve(ElementRegistry.ParseId(id));

    /// <summary>Wraps the currently focused element (registering it so the reply can reference an id).</summary>
    public static Target? FocusedIn(IntPtr top)
    {
        var f = Uia.Focused();
        if (f == null) return null;
        try
        {
            var cached = f.BuildUpdatedCache(Uia.ProbeRequest);
            var raw = UiaTreeBuilder.FromCached(cached);
            raw.Native = f;
            var rec = S.Registry.Register(raw, top);
            return new Target { Rec = rec, Native = f, Top = top, Bounds = raw.Bounds };
        }
        catch { return null; }
    }

    public static T? Pattern<T>(IUIAutomationElement? e, int id) where T : class
    {
        if (e == null) return null;
        try { return e.GetCurrentPattern(id) as T; } catch { return null; }
    }

    /// <summary>Point to click: UIA clickable point when it lies inside the element, else the visible center.</summary>
    /// <summary>Toggles and waits briefly for the new state: web content reports it asynchronously.</summary>
    public static ToggleState ToggleAndWait(IUIAutomationTogglePattern tg)
    {
        var before = tg.CurrentToggleState;
        tg.Toggle();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var now = tg.CurrentToggleState;
        while (now == before && sw.ElapsedMilliseconds < 800) { Thread.Sleep(15); now = tg.CurrentToggleState; }
        return now;
    }

    public static (int X, int Y) PointOf(Target t)
    {
        var b = LiveBounds(t);
        if (t.U is { } e)
        {
            try
            {
                if (e.GetClickablePoint(out var p) != 0 && (b.IsEmpty || b.Contains(p.x, p.y))) return (p.x, p.y);
            }
            catch { }
        }
        if (b.IsEmpty) throw new ToolError(ErrorCodes.NotSupported, $"{t.Desc} has no on-screen bounds (hidden or scrolled away). Scroll it into view first: scroll(id={t.Rec.Id}, into_view=true).");
        var vs = WindowFinder.Info(t.Top).Bounds.Intersect(Displays.VirtualScreen());
        var vis = vs.IsEmpty ? b : b.Intersect(vs);
        if (vis.IsEmpty) throw new ToolError(ErrorCodes.NotSupported, $"{t.Desc} is outside the visible window area. Scroll it into view first: scroll(id={t.Rec.Id}, into_view=true).");
        return (vis.CenterX, vis.CenterY);
    }

    public static Box LiveBounds(Target t)
    {
        try
        {
            if (t.U is { } e) { var r = e.CurrentBoundingRectangle; t.Bounds = Box.FromLTRB(r.left, r.top, r.right, r.bottom); }
            else if (t.M is { } m) { m.Acc.accLocation(out int l, out int tp, out int w, out int h, m.Child); t.Bounds = new Box(l, tp, w, h); }
        }
        catch { }
        return t.Bounds;
    }

    /// <summary>Makes sure a real mouse event at (x,y) lands in <paramref name="top"/>; brings it forward when covered.</summary>
    public static string? EnsurePointReachable(IntPtr top, int x, int y)
    {
        string? note = null;
        if (!Hits(top, x, y))
        {
            note = "brought window to front (" + Focus.BringToFront(top) + ")";
            Thread.Sleep(60);
            if (!Hits(top, x, y))
            {
                var other = Win32.RootOf(Win32.WindowFromPoint(new POINT { X = x, Y = y }));
                throw new ToolError(ErrorCodes.Failed, $"Point {x},{y} is covered by {Text.Quote(Win32.GetWindowTitle(other))} ({Win32.GetProcessName(Win32.GetPid(other))}); nothing was clicked.");
            }
        }
        return note;
    }

    private static bool Hits(IntPtr top, int x, int y)
    {
        var h = Win32.WindowFromPoint(new POINT { X = x, Y = y });
        if (h == IntPtr.Zero) return false;
        var r = Win32.RootOf(h);
        return r == Win32.RootOf(top) || Win32.GetWindow(r, 4 /* GW_OWNER */) == top || Win32.GetPid(r) == Win32.GetPid(top) && Win32.GetClassNameOf(r) is "#32768" or "Xaml_WindowedPopupClass";
    }

    /// <summary>Runs a pattern call that may block (e.g. Invoke opening a modal dialog) on a side thread.</summary>
    private static bool RunBounded(Action a, int ms)
    {
        Exception? err = null;
        var th = new Thread(() => { try { a(); } catch (Exception e) { err = e; } }) { IsBackground = true, Name = "uia-invoke" };
        th.SetApartmentState(ApartmentState.MTA);
        th.Start();
        if (!th.Join(ms)) return false;
        if (err != null) throw err is COMException ? new ToolError(ErrorCodes.Failed, "UIA pattern call failed: " + err.Message) : err;
        return true;
    }

    // ---------------------------------------------------------------- click

    public static string Click(Target t, MouseButton button, int count, IReadOnlyList<KeyStroke>? modifiers, bool forceMouse)
    {
        Highlighter.Flash(LiveBounds(t));
        bool plain = button == MouseButton.Left && count == 1 && (modifiers == null || modifiers.Count == 0);
        if (plain && !forceMouse)
        {
            var path = TryPatternClick(t);
            if (path != null) return path;
        }
        var (x, y) = PointOf(t);
        var note = EnsurePointReachable(t.Top, x, y);
        InputSender.Click(x, y, button, count, modifiers);
        return $"mouse {(count == 2 ? "double-" : "")}{button.ToString().ToLowerInvariant()} click at {x},{y}" + (note != null ? "; " + note : "");
    }

    /// <summary>Returns the pattern used, or null when no pattern applies.</summary>
    public static string? TryPatternClick(Target t)
    {
        if (t.M is { } m)
        {
            try
            {
                if (!string.IsNullOrEmpty(m.Acc.get_accDefaultAction(m.Child))) { m.Acc.accDoDefaultAction(m.Child); return "IAccessible default action"; }
            }
            catch { }
            return null;
        }
        var e = t.U!;
        int ct = t.Rec.ControlType;
        if (ct is ControlTypes.CheckBox && Pattern<IUIAutomationTogglePattern>(e, PatternIds.Toggle) is { } tg0)
        {
            return $"Toggle (now {ToggleName(ToggleAndWait(tg0))})";
        }
        if (ct is not (ControlTypes.Edit or ControlTypes.Document) && Pattern<IUIAutomationInvokePattern>(e, PatternIds.Invoke) is { } inv)
        {
            return RunBounded(inv.Invoke, 1500) ? "Invoke" : "Invoke (call still pending: it probably opened a modal dialog)";
        }
        if (Pattern<IUIAutomationTogglePattern>(e, PatternIds.Toggle) is { } tg)
        {
            return $"Toggle (now {ToggleName(ToggleAndWait(tg))})";
        }
        if (ct is ControlTypes.ListItem or ControlTypes.TabItem or ControlTypes.RadioButton or ControlTypes.TreeItem or ControlTypes.DataItem
            && Pattern<IUIAutomationSelectionItemPattern>(e, PatternIds.SelectionItem) is { } sel)
        {
            sel.Select();
            return "SelectionItem.Select";
        }
        if (Pattern<IUIAutomationExpandCollapsePattern>(e, PatternIds.ExpandCollapse) is { } ec)
        {
            var st = ec.CurrentExpandCollapseState;
            if (st == ExpandCollapseState.ExpandCollapseState_Expanded) { ec.Collapse(); return "ExpandCollapse.Collapse"; }
            if (st != ExpandCollapseState.ExpandCollapseState_LeafNode) { RunBounded(ec.Expand, 1500); return "ExpandCollapse.Expand"; }
        }
        if (Pattern<IUIAutomationSelectionItemPattern>(e, PatternIds.SelectionItem) is { } sel2)
        {
            sel2.Select();
            return "SelectionItem.Select";
        }
        if (ct is ControlTypes.Edit or ControlTypes.Document or ControlTypes.ComboBox)
        {
            try { e.SetFocus(); return "SetFocus"; } catch { }
        }
        if (Pattern<IUIAutomationLegacyIAccessiblePattern>(e, PatternIds.LegacyIAccessible) is { } la)
        {
            try
            {
                if (!string.IsNullOrEmpty(la.CurrentDefaultAction)) { RunBounded(la.DoDefaultAction, 1500); return $"LegacyIAccessible.DoDefaultAction ({la.CurrentDefaultAction})"; }
            }
            catch { }
        }
        return null;
    }

    private static string ToggleName(ToggleState s) => s switch
    {
        ToggleState.ToggleState_On => "checked",
        ToggleState.ToggleState_Off => "unchecked",
        _ => "mixed",
    };

    // ---------------------------------------------------------------- typing

    public static string? ReadValue(Target t)
    {
        try
        {
            if (t.M is { } m) return m.Acc.get_accValue(m.Child);
            if (Pattern<IUIAutomationValuePattern>(t.U, PatternIds.Value) is { } vp) return vp.CurrentValue;
        }
        catch { }
        return null;
    }

    private static bool IsPassword(Target t)
    {
        try { return t.U?.CurrentIsPassword == 1; } catch { return false; }
    }

    /// <summary>Types text into the element. ValuePattern first (works in background windows), else verified keystrokes.</summary>
    public static string Type(Target t, string text, bool clear, bool enter, bool forceKeys, CancellationToken ct)
    {
        Highlighter.Flash(LiveBounds(t));
        string? how = null;
        if (!forceKeys && !text.Contains('\n') || !forceKeys && t.Rec.ControlType is ControlTypes.Document or ControlTypes.Edit)
            how = TrySetValue(t, text, clear);
        if (how == null)
        {
            KeysInto(t, text, clear, ct);
            how = "keystrokes";
        }
        if (enter)
        {
            PrepareKeys(t);
            InputSender.Press(KeyParser.VK_RETURN);
            how += " + Enter";
        }
        return how;
    }

    private static string? TrySetValue(Target t, string text, bool clear)
    {
        if (t.M is { } m)
        {
            try
            {
                var cur = clear ? "" : m.Acc.get_accValue(m.Child) ?? "";
                m.Acc.put_accValue(m.Child, cur + text);
                return m.Acc.get_accValue(m.Child) == cur + text ? "IAccessible.put_accValue" : null;
            }
            catch { return null; }
        }
        var vp = Pattern<IUIAutomationValuePattern>(t.U, PatternIds.Value);
        if (vp == null) return null;
        try
        {
            if (vp.CurrentIsReadOnly != 0) return null;
            var before = vp.CurrentValue ?? "";
            var want = clear ? text : before + text;
            vp.SetValue(want);
            if (IsPassword(t)) return "ValuePattern";
            var after = vp.CurrentValue ?? "";
            if (Norm(after) == Norm(want)) return "ValuePattern";
            if (Norm(after) == Norm(before) && want != before) return null; // ignored: fall back to keys
            // Some controls reformat (e.g. spin boxes); accept if the text is in there.
            if (after.Contains(text.Trim(), StringComparison.Ordinal)) return "ValuePattern";
            // Partially applied: restore and fall back to keys.
            try { vp.SetValue(before); } catch { }
            return null;
        }
        catch (COMException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string Norm(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Foreground + keyboard focus on the target, verified.</summary>
    public static void PrepareKeys(Target t)
    {
        EmergencyStop.ThrowIfStopped();
        Focus.BringToFront(t.Top);
        try { t.U?.SetFocus(); } catch { }
        try { if (t.M is { } m) m.Acc.accSelect(1 /* SELFLAG_TAKEFOCUS */, m.Child); } catch { }
        Thread.Sleep(30);
        Focus.EnsureForeground(t.Top, "type");
        if (t.U is { } e && !HasFocusWithin(e))
        {
            // Click into it as a last resort (text fields that ignore SetFocus).
            var (x, y) = PointOf(t);
            EnsurePointReachable(t.Top, x, y);
            InputSender.Click(x, y);
            Thread.Sleep(60);
            Focus.EnsureForeground(t.Top, "type");
            if (!HasFocusWithin(e))
                throw new ToolError(ErrorCodes.FocusFailed, $"{t.Desc} did not take keyboard focus; nothing was typed. Click it first or pick the editable child element.");
        }
    }

    private static bool HasFocusWithin(IUIAutomationElement e)
    {
        try
        {
            if (e.CurrentHasKeyboardFocus != 0) return true;
            var f = Uia.Focused();
            if (f == null) return false;
            if (Uia.A.CompareElements(f, e) != 0) return true;
            var walker = Uia.A.ControlViewWalker;
            var p = f;
            for (int i = 0; i < 8 && p != null; i++)
            {
                p = walker.GetParentElement(p);
                if (p != null && Uia.A.CompareElements(p, e) != 0) return true;
            }
            // Focus inside a composite edit (e.g. a combobox's inner edit) counts too.
            var fr = f.CurrentBoundingRectangle; var er = e.CurrentBoundingRectangle;
            return fr.left >= er.left && fr.top >= er.top && fr.right <= er.right && fr.bottom <= er.bottom && fr.right > fr.left;
        }
        catch { return false; }
    }

    private static void KeysInto(Target t, string text, bool clear, CancellationToken ct)
    {
        PrepareKeys(t);
        if (clear)
        {
            InputSender.SendChord(KeyParser.ParseChord("ctrl+a"), t.Top);
            InputSender.Press(0x2E /* VK_DELETE */, true);
        }
        const int chunk = 32;
        for (int i = 0; i < text.Length; i += chunk)
        {
            ct.ThrowIfCancellationRequested();
            EmergencyStop.ThrowIfStopped();
            Focus.EnsureForeground(t.Top, "keep typing");
            InputSender.TypeText(text.Substring(i, Math.Min(chunk, text.Length - i)), ct);
        }
    }

    // ---------------------------------------------------------------- scroll

    public static string ScrollIntoView(Target t)
    {
        if (Pattern<IUIAutomationScrollItemPattern>(t.U, PatternIds.ScrollItem) is { } si)
        {
            si.ScrollIntoView();
            Thread.Sleep(80);
            var b = LiveBounds(t);
            return $"ScrollItem.ScrollIntoView (now @{b})";
        }
        // Fallback: scroll the nearest scrollable ancestor until the element's box is inside it.
        var sc = ScrollableAncestor(t.U);
        if (sc.Pattern == null) throw new ToolError(ErrorCodes.NotSupported, $"{t.Desc} cannot be scrolled into view (no ScrollItem pattern or scrollable container).");
        var view = Rect(sc.Element!);
        for (int i = 0; i < 40; i++)
        {
            var b = LiveBounds(t);
            if (!b.IsEmpty && b.Y >= view.Y && b.Bottom <= view.Bottom) return $"scrolled container {i} steps (now @{b})";
            var amount = b.IsEmpty || b.Y > view.Y ? ScrollAmount.ScrollAmount_SmallIncrement : ScrollAmount.ScrollAmount_SmallDecrement;
            sc.Pattern.Scroll(ScrollAmount.ScrollAmount_NoAmount, amount);
            Thread.Sleep(15);
        }
        return "scrolled container 40 steps (element may still be partly hidden)";
    }

    private static Box Rect(IUIAutomationElement e) { var r = e.CurrentBoundingRectangle; return Box.FromLTRB(r.left, r.top, r.right, r.bottom); }

    public static (IUIAutomationElement? Element, IUIAutomationScrollPattern? Pattern) ScrollableAncestor(IUIAutomationElement? e)
    {
        var walker = Uia.A.ControlViewWalker;
        for (int i = 0; i < 15 && e != null; i++)
        {
            var sp = Pattern<IUIAutomationScrollPattern>(e, PatternIds.Scroll);
            if (sp != null && (sp.CurrentVerticallyScrollable != 0 || sp.CurrentHorizontallyScrollable != 0)) return (e, sp);
            try { e = walker.GetParentElement(e); } catch { break; }
        }
        return (null, null);
    }

    public static string Scroll(Target t, string direction, int amount, bool page)
    {
        bool horizontal = direction is "left" or "right";
        bool forward = direction is "down" or "right";
        var (el, sp) = ScrollableAncestor(t.U);
        if (sp != null)
        {
            var inc = page ? (forward ? ScrollAmount.ScrollAmount_LargeIncrement : ScrollAmount.ScrollAmount_LargeDecrement)
                           : (forward ? ScrollAmount.ScrollAmount_SmallIncrement : ScrollAmount.ScrollAmount_SmallDecrement);
            int done = 0;
            for (; done < amount; done++)
            {
                double before = horizontal ? sp.CurrentHorizontalScrollPercent : sp.CurrentVerticalScrollPercent;
                try
                {
                    if (horizontal) sp.Scroll(inc, ScrollAmount.ScrollAmount_NoAmount); else sp.Scroll(ScrollAmount.ScrollAmount_NoAmount, inc);
                }
                catch (COMException) { break; }
                double after = horizontal ? sp.CurrentHorizontalScrollPercent : sp.CurrentVerticalScrollPercent;
                if (Math.Abs(after - before) < 0.001 && done > 0) break;
            }
            double pct = horizontal ? sp.CurrentHorizontalScrollPercent : sp.CurrentVerticalScrollPercent;
            var where = pct < 0 ? "" : pct <= 0.01 ? " (at start)" : pct >= 99.99 ? " (at end)" : $" (now {pct:0}%)";
            return $"ScrollPattern {direction} {done} {(page ? "page" : "line")}(s){where}";
        }
        var (x, y) = PointOf(t);
        InputSender.Wheel(x, y, forward ? -amount : amount, horizontal);
        return $"mouse wheel {direction} {amount} at {x},{y}";
    }

    // ---------------------------------------------------------------- selection

    public static bool? IsSelected(Target t)
    {
        try
        {
            if (Pattern<IUIAutomationSelectionItemPattern>(t.U, PatternIds.SelectionItem) is { } s) return s.CurrentIsSelected != 0;
            if (t.M is { } m && m.Acc.get_accState(m.Child) is int st) return (st & 0x2) != 0;
        }
        catch { }
        return null;
    }

    public static string Select(Target t, bool add)
    {
        Highlighter.Flash(LiveBounds(t));
        if (Pattern<IUIAutomationSelectionItemPattern>(t.U, PatternIds.SelectionItem) is { } s)
        {
            try
            {
                if (add) s.AddToSelection(); else s.Select();
                Thread.Sleep(30);
                if (s.CurrentIsSelected != 0) return add ? "SelectionItem.AddToSelection" : "SelectionItem.Select";
            }
            catch (COMException) { }
        }
        if (t.M is { } m)
        {
            try { m.Acc.accSelect(add ? 0x8 /* ADDSELECTION */ : 0x2 /* TAKESELECTION */, m.Child); return "IAccessible.accSelect"; } catch { }
        }
        var (x, y) = PointOf(t);
        EnsurePointReachable(t.Top, x, y);
        InputSender.Click(x, y, MouseButton.Left, 1, add ? new[] { new KeyStroke(KeyParser.VK_CONTROL, false) } : null);
        return add ? "ctrl+click" : "click";
    }
}
