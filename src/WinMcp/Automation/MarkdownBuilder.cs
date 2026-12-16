using System.Text;
using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>Converts a document subtree (web page, document view) into readable markdown.</summary>
public static class MarkdownBuilder
{
    public static string Build(RawNode doc, int maxChars, bool includeLinks = true)
    {
        var w = new Writer(maxChars, includeLinks);
        Block(doc, w, 0);
        return w.Finish();
    }

    private sealed class Writer(int max, bool links)
    {
        public readonly StringBuilder Sb = new();
        public readonly int Max = max;
        public readonly bool Links = links;
        public bool Full => Sb.Length >= Max;
        public void BlockText(string s)
        {
            if (Full || string.IsNullOrWhiteSpace(s)) return;
            if (Sb.Length > 0) Sb.Append("\n\n");
            Sb.Append(s.TrimEnd());
        }
        public void Line(string s)
        {
            if (Full || string.IsNullOrWhiteSpace(s)) return;
            if (Sb.Length > 0) Sb.Append('\n');
            Sb.Append(s.TrimEnd());
        }
        public string Finish()
        {
            var s = Sb.ToString();
            if (s.Length > Max) s = s[..Max] + "\n\n… (truncated)";
            return s;
        }
    }

    private static bool IsInline(RawNode n) =>
        n.HeadingLevel == 0 && (n.ControlType is ControlTypes.Text or ControlTypes.Hyperlink or ControlTypes.Image
            || (n.ControlType is ControlTypes.Custom or ControlTypes.Group && n.Children.Count > 0 && n.Children.All(IsInline) && n.AriaRole is null or "" or "generic" or "strong" or "emphasis" or "code" or "mark"));

    private static void Block(RawNode n, Writer w, int listDepth)
    {
        if (w.Full || n.Has(NodeStates.Offscreen) && n.Children.Count == 0 && string.IsNullOrEmpty(n.Name)) return;
        if (n.HeadingLevel is > 0 and < 10)
        {
            w.BlockText(new string('#', Math.Min(6, n.HeadingLevel)) + " " + InlineOf(n, w.Links));
            return;
        }
        switch (n.ControlType)
        {
            case ControlTypes.List:
            case ControlTypes.Tree:
                if (listDepth == 0) w.Sb.Append(w.Sb.Length > 0 ? "\n" : "");
                foreach (var item in n.Children)
                {
                    if (item.ControlType is ControlTypes.ListItem or ControlTypes.TreeItem)
                    {
                        var inline = item.Children.Where(IsInline).ToList();
                        var text = inline.Count > 0 ? string.Join(" ", inline.Select(c => Inline(c, w.Links))) : Text.Clean(item.Name);
                        w.Line(new string(' ', listDepth * 2) + "- " + Text.Clean(text));
                        foreach (var c in item.Children.Where(c => !IsInline(c))) Block(c, w, listDepth + 1);
                    }
                    else Block(item, w, listDepth + 1);
                }
                return;
            case ControlTypes.Table:
            case ControlTypes.DataGrid:
                Table(n, w);
                return;
            case ControlTypes.Edit:
            case ControlTypes.ComboBox:
                w.BlockText($"[{Roles.Of(n.ControlType)}: {Text.Clean(n.Name)}{(string.IsNullOrEmpty(n.Value) || n.Has(NodeStates.Password) ? "" : " = " + Text.Clean(n.Value))}]");
                return;
            case ControlTypes.Button:
                if (!string.IsNullOrWhiteSpace(n.Name)) w.BlockText($"[button: {Text.Clean(n.Name)}]");
                return;
            case ControlTypes.CheckBox:
            case ControlTypes.RadioButton:
                w.BlockText($"[{(n.Has(NodeStates.Checked) ? "x" : " ")}] {Text.Clean(n.Name)}");
                return;
        }
        if (n.Children.Count == 0)
        {
            if (n.ControlType is ControlTypes.Text or ControlTypes.Hyperlink or ControlTypes.Image) w.BlockText(Inline(n, w.Links));
            return;
        }
        // Group consecutive inline children into one paragraph.
        var para = new List<string>();
        foreach (var c in n.Children)
        {
            if (IsInline(c)) { para.Add(Inline(c, w.Links)); continue; }
            Flush(para, w);
            Block(c, w, listDepth);
        }
        Flush(para, w);
    }

    private static void Flush(List<string> para, Writer w)
    {
        if (para.Count == 0) return;
        w.BlockText(Text.Clean(string.Join(" ", para.Where(s => s.Length > 0))));
        para.Clear();
    }

    private static string InlineOf(RawNode n, bool links) =>
        n.Children.Count == 0 ? Text.Clean(n.Name) : Text.Clean(string.Join(" ", n.Children.Select(c => Inline(c, links))));

    private static string Inline(RawNode n, bool links)
    {
        switch (n.ControlType)
        {
            case ControlTypes.Hyperlink:
            {
                var text = n.Children.Count > 0 ? Text.Clean(string.Join(" ", n.Children.Select(c => Inline(c, false)))) : Text.Clean(n.Name);
                if (text.Length == 0) text = Text.Clean(n.Name);
                var url = n.Value;
                return links && !string.IsNullOrEmpty(url) && !url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ? $"[{text}]({url})" : text;
            }
            case ControlTypes.Image:
                return string.IsNullOrWhiteSpace(n.Name) ? "" : $"![{Text.Clean(n.Name)}]";
            default:
                if (n.Children.Count > 0) return string.Join(" ", n.Children.Select(c => Inline(c, links)));
                return Text.Clean(n.Name);
        }
    }

    private static void Table(RawNode n, Writer w)
    {
        var rows = new List<List<string>>();
        void Collect(RawNode r)
        {
            foreach (var c in r.Children)
            {
                if (c.ControlType is ControlTypes.DataItem || c.Children.Count > 0 && c.Children.All(x => x.ControlType is ControlTypes.HeaderItem or ControlTypes.Custom or ControlTypes.Text or ControlTypes.DataItem) && c.ControlType != ControlTypes.Text)
                {
                    var cells = c.Children.Select(x => Text.Clean(x.Children.Count > 0 ? string.Join(" ", x.Children.Select(y => Inline(y, false))) : x.Name)).ToList();
                    if (cells.Count > 0) rows.Add(cells);
                }
                else if (c.Children.Count > 0) Collect(c);
            }
        }
        Collect(n);
        if (rows.Count == 0) { foreach (var c in n.Children) Block(c, w, 0); return; }
        int cols = rows.Max(r => r.Count);
        var sb = new StringBuilder();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            while (r.Count < cols) r.Add("");
            sb.Append("| ").Append(string.Join(" | ", r.Select(x => x.Replace("|", "\\|")))).Append(" |\n");
            if (i == 0) sb.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", cols))).Append('\n');
        }
        w.BlockText(sb.ToString());
    }
}
