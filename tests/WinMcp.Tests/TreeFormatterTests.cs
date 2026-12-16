using WinMcp.Automation;
using static WinMcp.Tests.T;

namespace WinMcp.Tests;

public class TreeFormatterTests
{
    private static string Render(RawNode root)
    {
        var r = Compact(root);
        int id = 1;
        foreach (var n in r.All()) n.Id = id++;
        return TreeFormatter.Render(r);
    }

    [Fact]
    public void Line_has_id_role_name_box_and_actions()
    {
        var text = Render(Window("App", Button("OK", new Box(10, 20, 30, 40))));
        Assert.Contains("[2] button \"OK\" @10,20,30,40 {click}", text);
    }

    [Fact]
    public void Edit_shows_value_and_type_action()
    {
        var text = Render(Window("App", Edit("Name", "Γιώργος")));
        Assert.Matches("\\[2\\] edit \"Name\" =\"Γιώργος\" @[0-9,]+ \\{[^}]*type[^}]*\\}", text);
    }

    [Fact]
    public void Password_value_is_masked()
    {
        var text = Render(Window("App", Edit("Password", "hunter2", NodeStates.Password)));
        Assert.DoesNotContain("hunter2", text);
    }

    [Fact]
    public void Checkbox_shows_state_and_is_not_typeable()
    {
        var cb = N(ControlTypes.CheckBox, "Music", actions: NodeActions.Toggle | NodeActions.Keys, states: NodeStates.Checked);
        var text = Render(Window("App", cb));
        var line = text.Split('\n').Single(l => l.Contains("\"Music\""));
        Assert.Contains("toggle", line);
        Assert.Contains("checked", line);
        Assert.DoesNotContain("type", line);
    }

    [Fact]
    public void Nesting_is_shown_by_indentation()
    {
        var text = Render(Window("App", N(ControlTypes.List, "Tasks", children: N(ControlTypes.ListItem, "Alpha", actions: NodeActions.Select))));
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int Indent(string s) => s.Length - s.TrimStart().Length;
        var list = lines.Single(l => l.Contains("\"Tasks\""));
        var item = lines.Single(l => l.Contains("\"Alpha\""));
        Assert.True(Indent(item) > Indent(list));
    }
}
