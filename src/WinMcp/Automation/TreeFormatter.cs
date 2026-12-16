using System.Text;
using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>Renders compact nodes as one line each: <c>[id] role "name" ="value" @x,y,w,h {actions} states</c>.</summary>
public static class TreeFormatter
{
    public static string Render(CompactResult r)
    {
        var sb = new StringBuilder(r.Emitted * 48);
        Render(r.Root, 0, sb);
        if (r.Truncated > 0)
        {
            var at = string.Join(", ", r.TruncatedAt.OrderByDescending(n => n.Omitted).Take(6).Select(n => $"[{n.Id}]"));
            sb.Append($"… truncated: {r.Truncated} more elements not shown (max_nodes). Expand a subtree with snapshot(root=<id>), e.g. {at}, or raise max_nodes.\n");
        }
        return sb.ToString();
    }

    private static void Render(CNode n, int depth, StringBuilder sb)
    {
        sb.Append(' ', depth);
        sb.Append(Line(n));
        sb.Append('\n');
        foreach (var c in n.Children) Render(c, depth + 1, sb);
    }

    public static string Line(CNode n) => Signature(n, withBounds: true);

    /// <summary>The line without bounds — used for diffing so that moving a window does not count as a change.</summary>
    public static string Signature(CNode n, bool withBounds = false)
    {
        var s = n.Src;
        var sb = new StringBuilder(64);
        sb.Append('[').Append(n.Id).Append("] ").Append(Roles.Of(s));
        if (n.Name.Length > 0) sb.Append(' ').Append(Text.Quote(n.Name));
        if (n.Value.Length > 0) sb.Append(" =").Append(s.Has(NodeStates.Password) ? "\"•••\"" : Text.Quote(n.Value));
        if (withBounds && !s.Bounds.IsEmpty) sb.Append(" @").Append(s.Bounds.ToString());
        var acts = Actions(s);
        if (acts.Length > 0) sb.Append(" {").Append(acts).Append('}');
        var st = States(s);
        if (st.Length > 0) sb.Append(' ').Append(st);
        if (n.Omitted > 0) sb.Append(" (+").Append(n.Omitted).Append(" more)");
        if (n.HiddenOffscreen > 0) sb.Append(" (+").Append(n.HiddenOffscreen).Append(" offscreen)");
        return sb.ToString();
    }

    public static string Actions(RawNode s)
    {
        var parts = new List<string>(4);
        if (s.Has(NodeActions.Invoke) || s.Has(NodeActions.DefaultAction)) parts.Add("click");
        if (s.Has(NodeActions.Toggle)) parts.Add("toggle");
        if (s.Has(NodeActions.Select)) parts.Add("select");
        if (s.Has(NodeActions.ExpandCollapse)) parts.Add("expand");
        if (!s.Has(NodeStates.ReadOnly) && (s.Has(NodeActions.SetValue) && s.ControlType is not (ControlTypes.CheckBox or ControlTypes.RadioButton or ControlTypes.List or ControlTypes.ListItem)
            || s.Has(NodeActions.Keys) && s.ControlType is ControlTypes.Edit or ControlTypes.Document or ControlTypes.ComboBox)) parts.Add("type");
        if (s.Has(NodeActions.Range)) parts.Add("range");
        if (s.Has(NodeActions.Scroll)) parts.Add("scroll");
        return string.Join(",", parts);
    }

    public static string States(RawNode s)
    {
        var parts = new List<string>(3);
        if (s.Has(NodeStates.Focused)) parts.Add("focused");
        if (s.Has(NodeStates.Disabled)) parts.Add("disabled");
        if (s.Has(NodeStates.Selected)) parts.Add("selected");
        if (s.Has(NodeStates.Checked)) parts.Add("checked");
        else if (s.Has(NodeStates.Mixed)) parts.Add("mixed");
        else if (s.Has(NodeActions.Toggle)) parts.Add("unchecked");
        if (s.Has(NodeStates.Expanded)) parts.Add("expanded");
        else if (s.Has(NodeStates.Collapsed)) parts.Add("collapsed");
        if (s.Has(NodeStates.ReadOnly) && s.ControlType is ControlTypes.Edit or ControlTypes.ComboBox) parts.Add("readonly");
        if (s.Has(NodeStates.Required)) parts.Add("required");
        if (s.Has(NodeStates.Modal)) parts.Add("modal");
        if (s.Has(NodeActions.Scroll) && s.ScrollV >= 0) parts.Add($"v{Math.Round(s.ScrollV)}%");
        return string.Join(" ", parts);
    }
}
