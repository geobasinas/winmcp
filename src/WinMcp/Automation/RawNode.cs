namespace WinMcp.Automation;

[Flags]
public enum NodeStates : uint
{
    None = 0, Focused = 1, Disabled = 2, Selected = 4, Checked = 8, Mixed = 16, Expanded = 32, Collapsed = 64,
    ReadOnly = 128, Password = 256, Required = 512, Offscreen = 1024, Focusable = 2048, Modal = 4096,
}

[Flags]
public enum NodeActions : uint
{
    None = 0, Invoke = 1, Toggle = 2, Select = 4, ExpandCollapse = 8, SetValue = 16, Scroll = 32, ScrollIntoView = 64,
    Range = 128, Text = 256, DefaultAction = 512, Window = 1024, SelectionContainer = 2048, Keys = 4096,
}

/// <summary>Backend-neutral accessibility node (UIA or MSAA/IAccessible2).</summary>
public sealed class RawNode
{
    public int ControlType;
    public string? Name;
    public string? Value;
    public string? AutomationId;
    public string? ClassName;
    public string? FrameworkId;
    public string? AriaRole;
    public Box Bounds;
    public NodeStates States;
    public NodeActions Actions;
    public int HeadingLevel;
    public double ScrollV = -1;
    public double ScrollH = -1;
    /// <summary>Stable identity key from the backend (UIA runtime id / IA2 unique id).</summary>
    public string? Key;
    /// <summary>Backend handle used to act on the element.</summary>
    public object? Native;
    public IntPtr Hwnd;
    public List<RawNode> Children = new();

    public bool Has(NodeStates s) => (States & s) != 0;
    public bool Has(NodeActions a) => (Actions & a) != 0;

    public int CountAll()
    {
        int n = 1;
        foreach (var c in Children) n += c.CountAll();
        return n;
    }

    public IEnumerable<RawNode> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }
}
