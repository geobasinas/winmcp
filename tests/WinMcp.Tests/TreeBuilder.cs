using WinMcp.Automation;

namespace WinMcp.Tests;

/// <summary>Tiny DSL for building RawNode trees in tests.</summary>
internal static class T
{
    private static int _key;

    public static RawNode N(int type, string? name = null, Box? box = null, NodeActions actions = NodeActions.None, NodeStates states = NodeStates.None,
        string? value = null, params RawNode[] children)
    {
        var n = new RawNode
        {
            ControlType = type, Name = name, Value = value, Bounds = box ?? new Box(10, 10, 100, 20), Actions = actions, States = states,
            Key = "k" + Interlocked.Increment(ref _key),
        };
        n.Children.AddRange(children);
        return n;
    }

    public static RawNode Window(string name, params RawNode[] children) => N(ControlTypes.Window, name, new Box(0, 0, 800, 600), children: children);
    public static RawNode Pane(params RawNode[] children) => N(ControlTypes.Pane, null, new Box(0, 0, 800, 600), children: children);
    public static RawNode Group(params RawNode[] children) => N(ControlTypes.Group, null, new Box(0, 0, 800, 600), children: children);
    public static RawNode Button(string? name, Box? box = null, params RawNode[] children) => N(ControlTypes.Button, name, box, NodeActions.Invoke, children: children);
    public static RawNode Text(string name, Box? box = null) => N(ControlTypes.Text, name, box);
    public static RawNode Edit(string name, string? value = null, NodeStates states = NodeStates.None) =>
        N(ControlTypes.Edit, name, null, NodeActions.SetValue | NodeActions.Keys, states, value);

    public static CompactResult Compact(RawNode root, int max = 300, bool offscreen = false, Box? clip = null) =>
        TreeCompactor.Compact(root, new CompactOptions { MaxNodes = max, IncludeOffscreen = offscreen, Clip = clip ?? new Box(0, 0, 800, 600) });

    public static List<CNode> All(CompactResult r) => r.All().ToList();
}
