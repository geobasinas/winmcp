using System.Text.RegularExpressions;

namespace WinMcp.IntegrationTests;

[Collection("desktop")]
public class ExplorerSettingsTests(ServerFixture f)
{
    [Fact]
    public async Task File_explorer_lists_and_multi_selects_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinMcpExplorerTest");
        Directory.CreateDirectory(dir);
        foreach (var n in new[] { "alpha.txt", "beta.txt", "gamma.txt", "δέλτα.txt" }) File.WriteAllText(Path.Combine(dir, n), n);
        var launch = await f.Ok("app", new { action = "launch", name = dir });
        var win = ServerFixture.Handle(launch);
        Assert.False(string.IsNullOrEmpty(win), launch);
        try
        {
            await f.Call("wait", new { until = "appear", window = win, name = "gamma", role = "item", timeout = 10 });
            var snap = await f.Measure("File Explorer", new { window = win });
            int a = ServerFixture.Id(snap, "item", @"alpha(\.txt)?");
            int g = ServerFixture.Id(snap, "item", @"gamma(\.txt)?");
            int d = ServerFixture.Id(snap, "item", @"δέλτα(\.txt)?");
            var sel = await f.Ok("select", new { ids = new[] { a, g, d } });
            Assert.Contains("3/3 items selected", sel);
            Assert.Equal(3, Regex.Matches(sel, "→ selected").Count);
            var after = await f.Ok("snapshot", new { window = win });
            Assert.Contains("selected", ServerFixture.LineOf(after, a));
            Assert.DoesNotContain("selected", ServerFixture.LineOf(after, ServerFixture.Id(after, "item", @"beta(\.txt)?")) ?? "");
        }
        finally { await f.Call("app", new { action = "close", window = win }); }
    }

    [Fact]
    public async Task Settings_navigates_by_clicking_and_waits_for_page()
    {
        var launch = await f.Ok("app", new { action = "launch", name = "ms-settings:" }, 30);
        var win = ServerFixture.Handle(launch);
        Assert.False(string.IsNullOrEmpty(win), launch);
        try
        {
            await f.Ok("wait", new { until = "stable", window = win, quiet_ms = 600, timeout = 10 });
            var snap = await f.Measure("Settings", new { window = win });
            Assert.Contains("Settings", snap);
            var target = ServerFixture.TryId(snap, "(item|button|link)", "(Personali[sz]ation|Apps|Accounts|Time & language)[^\"]*")
                         ?? ServerFixture.Id(snap, "(item|button|link)", "[^\"]+");
            var line = ServerFixture.LineOf(snap, target)!;
            var clicked = await f.Ok("click", new { id = target });
            Assert.Matches("Invoke|SelectionItem|Toggle|mouse", clicked);
            await f.Ok("wait", new { until = "stable", window = win, quiet_ms = 500, timeout = 10 });
            var after = await f.Ok("snapshot", new { window = win });
            Assert.NotEqual(snap, after);
            Console.WriteLine($"clicked {line}\n{clicked}");
        }
        finally { await f.Call("app", new { action = "close", window = win }); }
    }
}
