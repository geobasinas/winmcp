using WinMcp.Automation;
using static WinMcp.Tests.T;

namespace WinMcp.Tests;

public class TreeCompactorTests
{
    [Fact]
    public void Unnamed_layout_containers_are_hoisted()
    {
        var root = Window("App", Pane(Pane(Group(Button("OK")))));
        var r = Compact(root);
        Assert.Equal(2, r.Emitted);
        Assert.Single(r.Root.Children);
        Assert.Equal("OK", r.Root.Children[0].Name);
        Assert.Equal(ControlTypes.Button, r.Root.Children[0].Src.ControlType);
    }

    [Fact]
    public void Named_containers_are_kept()
    {
        var nav = N(ControlTypes.Pane, "Navigation", new Box(0, 0, 200, 600), children: Button("Home"));
        var r = Compact(Window("App", nav));
        Assert.Contains(All(r), n => n.Name == "Navigation");
    }

    [Fact]
    public void Offscreen_subtrees_are_dropped_and_counted()
    {
        var hidden = N(ControlTypes.Group, "Hidden panel", states: NodeStates.Offscreen, children: Button("Deep"));
        var r = Compact(Window("App", Button("Visible"), hidden));
        Assert.DoesNotContain(All(r), n => n.Name == "Deep" || n.Name == "Hidden panel");
        Assert.Contains(All(r), n => n.Name == "Visible");
        Assert.True(r.Root.HiddenOffscreen >= 1);
    }

    [Fact]
    public void Elements_outside_the_window_clip_are_dropped()
    {
        var r = Compact(Window("App", Button("In", new Box(10, 10, 50, 20)), Button("Out", new Box(5000, 10, 50, 20))));
        Assert.Contains(All(r), n => n.Name == "In");
        Assert.DoesNotContain(All(r), n => n.Name == "Out");
    }

    [Fact]
    public void Focused_element_survives_even_when_offscreen()
    {
        var f = N(ControlTypes.Edit, "Search", actions: NodeActions.SetValue, states: NodeStates.Offscreen | NodeStates.Focused);
        var r = Compact(Window("App", f));
        Assert.Contains(All(r), n => n.Name == "Search");
    }

    [Fact]
    public void Include_offscreen_keeps_everything()
    {
        var hidden = StateButton("Later", NodeStates.Offscreen);
        var r = TreeCompactor.Compact(Window("App", hidden), new CompactOptions { IncludeOffscreen = true, Clip = new Box(0, 0, 800, 600) });
        Assert.Contains(All(r), n => n.Name == "Later");
    }

    private static RawNode StateButton(string name, NodeStates states) => N(ControlTypes.Button, name, null, NodeActions.Invoke, states);

    [Fact]
    public void Scrollbars_and_thumbs_are_dropped()
    {
        var sb = N(ControlTypes.ScrollBar, "Vertical", actions: NodeActions.Range, children: N(ControlTypes.Thumb, "thumb"));
        var r = Compact(Window("App", Button("OK"), sb));
        Assert.DoesNotContain(All(r), n => n.Src.ControlType is ControlTypes.ScrollBar or ControlTypes.Thumb);
    }

    [Fact]
    public void Text_child_repeating_the_name_is_removed()
    {
        var r = Compact(Window("App", Button("Save", null, Text("Save"))));
        var save = All(r).Single(n => n.Name == "Save");
        Assert.Empty(save.Children);
    }

    [Fact]
    public void Unnamed_button_takes_its_label_from_text_children()
    {
        var r = Compact(Window("App", Button(null, null, Text("Send"), Text("now"))));
        var b = All(r).Single(n => n.Src.ControlType == ControlTypes.Button);
        Assert.Equal("Send now", b.Name);
        Assert.Empty(b.Children);
    }

    [Fact]
    public void Empty_decorations_disappear()
    {
        var r = Compact(Window("App", N(ControlTypes.Image), N(ControlTypes.Text, ""), N(ControlTypes.Group), Button("OK")));
        Assert.Equal(2, r.Emitted);
    }

    [Fact]
    public void List_row_cells_fold_into_the_row_value()
    {
        var row = N(ControlTypes.ListItem, "report.pdf", actions: NodeActions.Select, children: new[]
        {
            N(ControlTypes.Edit, "Name", value: "report.pdf", states: NodeStates.ReadOnly),
            N(ControlTypes.Edit, "Date modified", value: "2/3/2026", states: NodeStates.ReadOnly),
            N(ControlTypes.Edit, "Size", value: "120 KB", states: NodeStates.ReadOnly),
        });
        var r = Compact(Window("App", N(ControlTypes.List, "Items", actions: NodeActions.SelectionContainer, children: row)));
        var item = All(r).Single(n => n.Src.ControlType == ControlTypes.ListItem);
        Assert.Equal("report.pdf", item.Name);
        Assert.Equal("2/3/2026 | 120 KB", item.Value);
        Assert.Empty(item.Children);
    }

    [Fact]
    public void Chromium_clickable_wrapper_group_is_collapsed_into_the_control()
    {
        var wrapper = N(ControlTypes.Group, null, actions: NodeActions.Invoke, children: Edit("Email"));
        var r = Compact(Window("App", wrapper));
        Assert.Equal(2, r.Emitted);
        Assert.Equal(ControlTypes.Edit, r.Root.Children[0].Src.ControlType);
    }

    [Fact]
    public void Node_cap_truncates_breadth_first_and_reports_it()
    {
        var buttons = Enumerable.Range(1, 500).Select(i => Button("B" + i, new Box(10, i, 50, 1))).ToArray();
        var r = Compact(Window("Big", buttons), max: 50);
        Assert.Equal(50, r.Emitted);
        Assert.Equal(451, r.Truncated);
        Assert.Contains(r.Root, r.TruncatedAt);
        Assert.Contains(All(r), n => n.Name == "B1");
        Assert.DoesNotContain(All(r), n => n.Name == "B500");
        var text = TreeFormatter.Render(r);
        Assert.Contains("truncated", text);
        Assert.Contains("451", text);
    }

    [Fact]
    public void Cap_keeps_shallow_structure_before_deep_details()
    {
        var deep = N(ControlTypes.List, "Files", actions: NodeActions.SelectionContainer,
            children: Enumerable.Range(1, 100).Select(i => N(ControlTypes.ListItem, "f" + i, new Box(10, i * 2, 100, 2), NodeActions.Select)).ToArray());
        var r = Compact(Window("Explorer", Button("Back"), Button("Forward"), deep, Button("Close")), max: 20);
        foreach (var name in new[] { "Back", "Forward", "Files", "Close" }) Assert.Contains(All(r), n => n.Name == name);
    }

    [Fact]
    public void Typical_window_stays_within_a_few_thousand_tokens()
    {
        var rows = Enumerable.Range(1, 2000).Select(i => N(ControlTypes.ListItem, $"Document number {i}.docx", new Box(10, 10 + i % 500, 300, 1), NodeActions.Select)).ToArray();
        var r = Compact(Window("Huge", N(ControlTypes.List, "Items", children: rows)), max: 250);
        var text = TreeFormatter.Render(r);
        Assert.True(text.Length / 4 < 6000, $"~{text.Length / 4} tokens");
    }
}
