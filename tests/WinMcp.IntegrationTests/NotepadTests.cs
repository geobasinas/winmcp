using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WinMcp.IntegrationTests;

[Collection("desktop")]
public class NotepadTests(ServerFixture f)
{
    private static bool Win11NotepadInstalled()
    {
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"(Get-AppxPackage Microsoft.WindowsNotepad).Name\"") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return o.Contains("WindowsNotepad");
    }

    [Fact]
    public async Task Classic_notepad_type_edit_and_close_with_prompt()
    {
        var launch = await f.Ok("app", new { action = "launch", name = @"C:\Windows\System32\notepad.exe" });
        var win = ServerFixture.Handle(launch);
        Assert.False(string.IsNullOrEmpty(win), launch);
        try
        {
            var snap = await f.Measure("Classic Notepad", new { window = win });
            Assert.Contains("Notepad", snap);
            Assert.Matches(@"menubar|menu bar|item ""File""", snap.Replace("\"Application\"", ""));
            int editor = ServerFixture.Id(snap, "(edit|document)", "Text Editor");

            var typed = await f.Ok("type", new { id = editor, text = "Hello Γειά σου κόσμε 😀", clear = true });
            Assert.Contains("ValuePattern", typed);
            Assert.Contains("Γειά σου κόσμε", typed);

            // Keystroke path (focus verified) appends.
            var keys = await f.Ok("type", new { id = editor, text = " +keys", keys = true });
            Assert.Contains("keystrokes", keys);
            Assert.Contains("+keys", keys);

            await f.Ok("shortcut", new { keys = "ctrl+a", window = win });
            var after = await f.Ok("snapshot", new { window = win });
            Assert.Contains("Hello Γειά σου κόσμε", after);

            // Closing asks to save: the result names the prompt; answer it through its snapshot.
            var close = await f.Ok("app", new { action = "close", window = win });
            Assert.Contains("prompt", close);
            var prompt = Regex.Match(close, @"\((0x[0-9A-F]+)\)").Groups[1].Value;
            var dlg = await f.Ok("snapshot", new { window = prompt });
            int dont = ServerFixture.Id(dlg, "button", "Do(n't|n’t) Save");
            var clicked = await f.Ok("click", new { id = dont });
            Assert.Contains("Invoke", clicked);
            var gone = await f.Ok("wait", new { until = "window_close", window = win, timeout = 5 });
            Assert.Contains("closed", gone);
            win = "";
        }
        finally
        {
            if (win != "") await f.Call("process", new { action = "kill", pid = PidOf(win) });
        }
    }

    private static int PidOf(string hwnd)
    {
        foreach (var p in Process.GetProcessesByName("notepad"))
            if (p.MainWindowHandle.ToInt64().ToString("X") == hwnd[2..]) return p.Id;
        return -1;
    }

    [SkippableFact]
    public async Task Windows11_notepad_type_and_tabs()
    {
        Skip.IfNot(Win11NotepadInstalled(), "Windows 11 Notepad (Microsoft.WindowsNotepad) is not installed on this machine.");
        var launch = await f.Ok("app", new { action = "launch", name = "Notepad" });
        var win = ServerFixture.Handle(launch);
        try
        {
            var snap = await f.Measure("Windows 11 Notepad", new { window = win });
            int editor = ServerFixture.Id(snap, "(edit|document)", "[^\"]*");
            var typed = await f.Ok("type", new { id = editor, text = "Καλημέρα from WinMcp", clear = true });
            Assert.Contains("Καλημέρα", typed);
        }
        finally
        {
            await f.Call("shortcut", new { keys = "ctrl+a del", window = win });
            await f.Call("app", new { action = "close", window = win });
        }
    }

    [Fact]
    public async Task Stale_id_after_window_closes_never_acts_on_something_else()
    {
        var launch = await f.Ok("app", new { action = "launch", name = @"C:\Windows\System32\notepad.exe" });
        var win = ServerFixture.Handle(launch);
        var snap = await f.Ok("snapshot", new { window = win });
        int editor = ServerFixture.Id(snap, "(edit|document)", "Text Editor");
        await f.Ok("app", new { action = "close", window = win });
        await f.Ok("wait", new { until = "window_close", window = win, timeout = 5 });
        var (text, err, _) = await f.Call("type", new { id = editor, text = "should not appear anywhere" });
        Assert.True(err);
        Assert.Matches("WINDOW_CLOSED|STALE_ELEMENT", text);
        Assert.Contains("snapshot", text);

        var (t2, e2, _) = await f.Call("click", new { id = 999999 });
        Assert.True(e2);
        Assert.Contains("UNKNOWN_ID", t2);
    }
}
