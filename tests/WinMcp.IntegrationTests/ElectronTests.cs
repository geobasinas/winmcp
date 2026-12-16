using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WinMcp.IntegrationTests;

[Collection("desktop")]
public class ElectronTests(ServerFixture f)
{
    private static string? ElectronExe()
    {
        var env = Environment.GetEnvironmentVariable("WINMCP_ELECTRON");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        foreach (var p in new[] { Path.Combine(ServerFixture.RepoRoot, "tests", "fixtures", "electron-app", "node_modules", "electron", "dist", "electron.exe"), @"C:\scratch\electron\node_modules\electron\dist\electron.exe" })
            if (File.Exists(p)) return p;
        return null;
    }

    [SkippableFact]
    public async Task Electron_app_type_click_and_multi_select()
    {
        var exe = ElectronExe();
        Skip.If(exe == null, "Electron not found: run npm install electron in tests/fixtures/electron-app or set WINMCP_ELECTRON");
        foreach (var p in Process.GetProcessesByName("electron")) { try { if (p.MainWindowTitle.Contains("WinMcp Electron Fixture")) p.Kill(true); } catch { } }
        var app = Path.Combine(ServerFixture.RepoRoot, "tests", "fixtures", "electron-app");
        await f.Ok("app", new { action = "launch", name = exe, args = $"\"{app}\"" }, 40);
        var opened = await f.Ok("wait", new { until = "window_open", name = "WinMcp Electron Fixture", timeout = 20 });
        var win = ServerFixture.Handle(opened);
        try
        {
            var (w8, err, _) = await f.Call("wait", new { until = "appear", window = win, name = "Add task", role = "button", timeout = 15 });
            if (err) Assert.Fail(w8 + "\n" + await f.Evidence(win, "electron-fail"));
            var snap = await f.Measure("Electron fixture", new { window = win });
            int task = ServerFixture.Id(snap, "edit", "Task");
            int add = ServerFixture.Id(snap, "button", "Add task");
            var typed = await f.Ok("type", new { id = task, text = "Δέλτα task" });
            Assert.Contains("Δέλτα task", typed);
            var clicked = await f.Ok("click", new { id = add });
            Assert.Contains("Invoke", clicked);
            Assert.Contains("Δέλτα task", clicked); // the diff shows the new list item
            var after = await f.Ok("snapshot", new { window = win });
            int alpha = ServerFixture.Id(after, "item", "Alpha");
            int gamma = ServerFixture.Id(after, "item", "Gamma");
            var sel = await f.Ok("select", new { ids = new[] { alpha, gamma } });
            Assert.Contains("2/2", sel);
            await f.Ok("wait", new { until = "appear", window = win, name = "Selected: Alpha,Gamma", timeout = 5 });
            int done = ServerFixture.Id(after, "checkbox", "Mark as done");
            var tog = await f.Ok("click", new { id = done });
            Assert.Contains("Toggle (now checked)", tog);
        }
        finally { foreach (var p in Process.GetProcessesByName("electron")) { try { if (p.MainWindowTitle.Contains("WinMcp Electron Fixture")) p.Kill(true); } catch { } } }
    }
}
