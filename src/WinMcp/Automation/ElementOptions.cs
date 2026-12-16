using Interop.UIAutomationClient;
using WinMcp.Input;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>Choosing an option in comboboxes / lists / menus, and setting checkbox state. UIA thread only.</summary>
public static class ElementOptions
{
    public static string SetChecked(Target t, bool want)
    {
        var tg = ElementActions.Pattern<IUIAutomationTogglePattern>(t.U, PatternIds.Toggle);
        if (tg != null)
        {
            // Web content applies toggles asynchronously: wait for each toggle to land before deciding to toggle again.
            for (int i = 0; i < 3 && (tg.CurrentToggleState == ToggleState.ToggleState_On) != want; i++)
            {
                var before = tg.CurrentToggleState;
                tg.Toggle();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (tg.CurrentToggleState == before && sw.ElapsedMilliseconds < 800) Thread.Sleep(15);
            }
            bool now = tg.CurrentToggleState == ToggleState.ToggleState_On;
            if (now != want) throw new ToolError(ErrorCodes.Failed, $"{t.Desc} did not change to {(want ? "checked" : "unchecked")}.");
            return want ? "checked (Toggle)" : "unchecked (Toggle)";
        }
        var sel = ElementActions.Pattern<IUIAutomationSelectionItemPattern>(t.U, PatternIds.SelectionItem);
        if (sel != null && want) { sel.Select(); return "selected (SelectionItem)"; }
        var path = ElementActions.Click(t, MouseButton.Left, 1, null, false);
        return $"clicked ({path})";
    }

    /// <summary>Selects the option named <paramref name="option"/> inside a combobox, list, tab list or menu.</summary>
    public static string Choose(Target t, string option)
    {
        var e = t.U ?? throw new ToolError(ErrorCodes.NotSupported, $"{t.Desc} does not support choosing options.");
        Safety.Highlighter.Flash(ElementActions.LiveBounds(t));
        var ec = ElementActions.Pattern<IUIAutomationExpandCollapsePattern>(e, PatternIds.ExpandCollapse);
        var item = FindOption(e, option);
        bool expanded = false;
        if (item == null && ec != null)
        {
            try { ec.Expand(); expanded = true; } catch { }
            Thread.Sleep(200);
            item = FindOption(e, option) ?? FindInPopups(t.Top, option);
        }
        if (item == null)
        {
            // Editable combobox: type the value instead.
            var vp = ElementActions.Pattern<IUIAutomationValuePattern>(e, PatternIds.Value);
            if (vp != null && vp.CurrentIsReadOnly == 0)
            {
                vp.SetValue(option);
                if (expanded) try { ec!.Collapse(); } catch { }
                return $"set value {Text.Quote(option)} (no matching option; ValuePattern)";
            }
            if (expanded) try { ec!.Collapse(); } catch { }
            throw new ToolError(ErrorCodes.NotFound, $"No option {Text.Quote(option)} in {t.Desc}. Options: {string.Join(", ", ListOptions(e).Take(25).Select(Text.Quote))}");
        }
        string name = item.CurrentName;
        string how;
        var si = ElementActions.Pattern<IUIAutomationSelectionItemPattern>(item, PatternIds.SelectionItem);
        var inv = ElementActions.Pattern<IUIAutomationInvokePattern>(item, PatternIds.Invoke);
        if (si != null) { try { ElementActions.Pattern<IUIAutomationScrollItemPattern>(item, PatternIds.ScrollItem)?.ScrollIntoView(); } catch { } si.Select(); how = "SelectionItem"; }
        else if (inv != null) { inv.Invoke(); how = "Invoke"; }
        else
        {
            var r = item.CurrentBoundingRectangle;
            int x = (r.left + r.right) / 2, y = (r.top + r.bottom) / 2;
            ElementActions.EnsurePointReachable(t.Top, x, y);
            InputSender.Click(x, y);
            how = "mouse";
        }
        Thread.Sleep(60);
        if (ec != null)
        {
            try { if (ec.CurrentExpandCollapseState == ExpandCollapseState.ExpandCollapseState_Expanded) ec.Collapse(); } catch { }
        }
        var now = ElementActions.ReadValue(t);
        return $"chose {Text.Quote(name)} ({how})" + (now != null && now.Length > 0 ? $"; value now {Text.Quote(Text.Truncate(now, 80))}" : "");
    }

    private static readonly int[] OptionTypes = { ControlTypes.ListItem, ControlTypes.MenuItem, ControlTypes.TabItem, ControlTypes.TreeItem, ControlTypes.DataItem, ControlTypes.RadioButton };

    private static IUIAutomationCondition OptionCondition()
    {
        var a = Uia.A;
        IUIAutomationCondition c = a.CreatePropertyCondition(P.ControlType, OptionTypes[0]);
        foreach (var t in OptionTypes.Skip(1)) c = a.CreateOrCondition(c, a.CreatePropertyCondition(P.ControlType, t));
        return c;
    }

    public static IEnumerable<string> ListOptions(IUIAutomationElement e)
    {
        var all = e.FindAll(TreeScope.TreeScope_Descendants, OptionCondition());
        for (int i = 0; i < all.Length && i < 200; i++) yield return all.GetElement(i).CurrentName;
    }

    private static IUIAutomationElement? FindOption(IUIAutomationElement scope, string option)
    {
        IUIAutomationElementArray all;
        try { all = scope.FindAll(TreeScope.TreeScope_Descendants, OptionCondition()); } catch { return null; }
        return Best(all, option);
    }

    private static IUIAutomationElement? Best(IUIAutomationElementArray all, string option)
    {
        var q = Text.Fold(option);
        IUIAutomationElement? prefix = null, contains = null;
        for (int i = 0; i < all.Length; i++)
        {
            var el = all.GetElement(i);
            var n = Text.Fold(el.CurrentName);
            if (n == q) return el;
            if (prefix == null && n.StartsWith(q)) prefix = el;
            else if (contains == null && n.Contains(q)) contains = el;
        }
        return prefix ?? contains;
    }

    /// <summary>XAML/WinForms dropdowns render items in a separate popup window of the same process.</summary>
    private static IUIAutomationElement? FindInPopups(IntPtr top, string option)
    {
        uint pid = Win32.GetPid(top);
        foreach (var h in Observer.VisibleTopLevel())
        {
            if (h == top || Win32.GetPid(h) != pid) continue;
            try
            {
                var found = FindOption(Uia.FromHandle(h), option);
                if (found != null) return found;
            }
            catch { }
        }
        return null;
    }
}
