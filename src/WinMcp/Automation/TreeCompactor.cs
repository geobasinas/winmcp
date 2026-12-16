using WinMcp.Util;

namespace WinMcp.Automation;

public sealed class CompactOptions
{
    public int MaxNodes { get; set; } = 300;
    public int MaxNameLength { get; set; } = 80;
    public int MaxValueLength { get; set; } = 100;
    public bool IncludeOffscreen { get; set; }
    /// <summary>Visible area (window bounds clipped to the virtual screen). Nodes entirely outside are dropped.</summary>
    public Box? Clip { get; set; }
}

/// <summary>A node of the compacted tree.</summary>
public sealed class CNode
{
    public required RawNode Src { get; init; }
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public List<CNode> Children { get; set; } = new();
    /// <summary>Number of direct child subtrees dropped because they were off-screen.</summary>
    public int HiddenOffscreen { get; set; }
    /// <summary>Number of descendant nodes cut by the node budget.</summary>
    public int Omitted { get; set; }
    public int Id { get; set; }

    public int Count()
    {
        int n = 1;
        foreach (var c in Children) n += c.Count();
        return n;
    }
}

public sealed class CompactResult
{
    public required CNode Root { get; init; }
    public int RawCount { get; init; }
    public int Emitted { get; init; }
    public int Truncated { get; init; }
    public List<CNode> TruncatedAt { get; init; } = new();

    public IEnumerable<CNode> All()
    {
        var stack = new Stack<CNode>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
    }
}

/// <summary>
/// Turns a raw accessibility tree into a compact tree: drops off-screen and decorative subtrees,
/// hoists unnamed layout containers, merges redundant text children, and caps the node count (breadth-first).
/// </summary>
public static class TreeCompactor
{
    private static readonly HashSet<int> DropTypes = new()
    {
        ControlTypes.ScrollBar, ControlTypes.Thumb, ControlTypes.Separator, ControlTypes.TitleBar,
    };

    private static readonly HashSet<int> LayoutTypes = new()
    {
        ControlTypes.Pane, ControlTypes.Group, ControlTypes.Custom, ControlTypes.Window, ControlTypes.Document,
    };

    public static CompactResult Compact(RawNode root, CompactOptions o)
    {
        int raw = root.CountAll();
        var list = Visit(root, o, isRoot: true, parentName: null, out _);
        var top = list.Count == 1 ? list[0] : new CNode { Src = root, Name = Text.Truncate(Text.Clean(root.Name), o.MaxNameLength), Children = list };
        int total = top.Count();
        var truncatedAt = new List<CNode>();
        int truncated = 0;
        if (total > o.MaxNodes) truncated = Cap(top, Math.Max(1, o.MaxNodes), truncatedAt);
        return new CompactResult { Root = top, RawCount = raw, Emitted = total - truncated, Truncated = truncated, TruncatedAt = truncatedAt };
    }

    private static bool IsHidden(RawNode n, CompactOptions o)
    {
        if (o.IncludeOffscreen) return false;
        if (n.Has(NodeStates.Focused)) return false;
        if (n.Has(NodeStates.Offscreen)) return true;
        if (o.Clip is { } clip && !n.Bounds.IsEmpty && !clip.Intersects(n.Bounds)) return true;
        return false;
    }

    private static List<CNode> Visit(RawNode n, CompactOptions o, bool isRoot, string? parentName, out int hidden)
    {
        hidden = 0;
        var result = new List<CNode>(1);
        if (!isRoot && IsHidden(n, o)) { hidden = 1; return result; }
        if (!isRoot && DropTypes.Contains(n.ControlType)) return result;

        string name = Text.Truncate(Text.Clean(n.Name), o.MaxNameLength);
        string value = n.ControlType == ControlTypes.Hyperlink ? "" : Text.Truncate(Text.Clean(n.Value), o.MaxValueLength);
        if (value == name) value = "";

        var children = new List<CNode>();
        int hiddenChildren = 0;
        foreach (var c in n.Children)
        {
            children.AddRange(Visit(c, o, false, name.Length > 0 ? name : parentName, out int h));
            hiddenChildren += h;
        }

        // Drop text children that only repeat this node's name.
        if (name.Length > 0)
            children.RemoveAll(ch => IsPlainLeafText(ch) && (ch.Name.Length == 0 || name.Contains(ch.Name, StringComparison.Ordinal)));

        // Pull the label of an unnamed control from its text-only children.
        if (name.Length == 0 && children.Count > 0 && children.All(IsPlainLeafText) && (n.Actions != NodeActions.None || !LayoutTypes.Contains(n.ControlType)))
        {
            name = Text.Truncate(string.Join(" ", children.Select(c => c.Name).Where(s => s.Length > 0)), o.MaxNameLength);
            children.Clear();
        }

        // Fold the cells of a list/grid row into the row line: item "report.pdf" ="2/3/2026 | PDF | 120 KB".
        if (n.ControlType is ControlTypes.ListItem or ControlTypes.DataItem or ControlTypes.TreeItem && children.Count > 0
            && children.All(c => c.Children.Count == 0 && c.Src.ControlType is ControlTypes.Edit or ControlTypes.Text or ControlTypes.Image))
        {
            var cells = new List<string>();
            foreach (var c in children)
            {
                var cell = c.Value.Length > 0 ? c.Value : c.Src.ControlType == ControlTypes.Text ? c.Name : "";
                if (cell.Length == 0 || cell == name) continue;
                cells.Add(cell);
            }
            if (name.Length == 0 && cells.Count > 0) { name = cells[0]; cells.RemoveAt(0); }
            if (cells.Count > 0 && value.Length == 0) value = Text.Truncate(string.Join(" | ", cells), o.MaxValueLength);
            children.Clear();
        }

        bool focused = n.Has(NodeStates.Focused);
        bool layout = LayoutTypes.Contains(n.ControlType) && n.ControlType != ControlTypes.Document;
        bool actionable = IsActionable(n);
        bool repeatsParent = name.Length > 0 && parentName != null && name == parentName && layout && !actionable;

        if (!isRoot && !focused && layout && !actionable && (name.Length == 0 || repeatsParent))
        {
            hidden = hiddenChildren;
            return children; // hoist
        }

        // Chromium wraps many controls in an unnamed "clickable" group: keep only the control.
        if (!isRoot && !focused && name.Length == 0 && value.Length == 0 && children.Count == 1
            && n.ControlType is ControlTypes.Group or ControlTypes.Custom or ControlTypes.Pane
            && (n.Actions & Interactive & ~(NodeActions.Invoke | NodeActions.DefaultAction)) == 0 && IsActionable(children[0].Src))
        {
            hidden = hiddenChildren;
            return children;
        }

        if (!isRoot && children.Count == 0 && name.Length == 0 && value.Length == 0 && !actionable && !focused
            && (layout || n.ControlType is ControlTypes.Text or ControlTypes.Image or ControlTypes.Group or ControlTypes.Custom))
        {
            return result; // empty decoration
        }

        result.Add(new CNode { Src = n, Name = name, Value = value, Children = children, HiddenOffscreen = hiddenChildren });
        return result;
    }

    public const NodeActions Interactive = NodeActions.Invoke | NodeActions.Toggle | NodeActions.Select | NodeActions.ExpandCollapse
        | NodeActions.SetValue | NodeActions.Keys | NodeActions.Range | NodeActions.DefaultAction;

    public static bool IsActionable(RawNode n)
    {
        var a = n.Actions & Interactive;
        if (n.Has(NodeStates.ReadOnly)) a &= ~(NodeActions.SetValue | NodeActions.Keys);
        return a != 0 || n.Has(NodeActions.Scroll) && n.Children.Count > 0;
    }

    private static bool IsPlainLeafText(CNode c) =>
        c.Children.Count == 0 && c.Src.ControlType == ControlTypes.Text && c.Src.HeadingLevel == 0
        && !IsActionable(c.Src) && c.Value.Length == 0;

    /// <summary>Keeps the first <paramref name="max"/> nodes in breadth-first order; returns how many were cut.</summary>
    private static int Cap(CNode root, int max, List<CNode> truncatedAt)
    {
        var keep = new HashSet<CNode>(ReferenceEqualityComparer.Instance);
        var q = new Queue<CNode>();
        q.Enqueue(root);
        while (q.Count > 0 && keep.Count < max)
        {
            var n = q.Dequeue();
            keep.Add(n);
            foreach (var c in n.Children) q.Enqueue(c);
        }
        int cut = 0;
        Prune(root, keep, truncatedAt, ref cut);
        return cut;
    }

    private static void Prune(CNode n, HashSet<CNode> keep, List<CNode> truncatedAt, ref int cut)
    {
        int omitted = 0;
        var kept = new List<CNode>(n.Children.Count);
        foreach (var c in n.Children)
        {
            if (keep.Contains(c)) kept.Add(c);
            else omitted += c.Count();
        }
        n.Children = kept;
        if (omitted > 0)
        {
            n.Omitted = omitted;
            cut += omitted;
            truncatedAt.Add(n);
        }
        foreach (var c in kept) Prune(c, keep, truncatedAt, ref cut);
    }
}
