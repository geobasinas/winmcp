using System.Net;
using System.Net.Http.Headers;
using ModelContextProtocol.Client;

namespace WinMcp.IntegrationTests;

[Collection("desktop")]
public class SystemToolTests(ServerFixture f)
{
    [Fact]
    public async Task Lists_all_tools()
    {
        var tools = await f.Client.ListToolsAsync();
        var names = tools.Select(t => t.Name).ToHashSet();
        foreach (var n in new[] { "snapshot", "screenshot", "ocr", "scrape", "displays", "click", "type", "scroll", "move", "shortcut", "select", "fill", "wait", "app", "shell", "file", "registry", "process", "clipboard", "notify" })
            Assert.Contains(n, names);
    }

    [Fact]
    public async Task Displays_reports_monitors_and_windows()
    {
        var t = await f.Ok("displays");
        Assert.Matches(@"monitor 1 primary .* \d+x\d+ .* scale \d+%", t);
        Assert.Contains("windows (front to back)", t);
    }

    [Fact]
    public async Task Desktop_snapshot_covers_windows_and_taskbar()
    {
        var t = await f.Ok("snapshot", new { scope = "desktop" });
        Assert.StartsWith("desktop |", t);
        Assert.Contains("taskbar", t);
    }

    [Fact]
    public async Task Shell_returns_output_exit_code_and_honours_timeout()
    {
        var t = await f.Ok("shell", new { command = "Write-Output ('Γειά ' + (6*7)); exit 3" });
        Assert.Contains("exit code 3", t);
        Assert.Contains("Γειά 42", t);
        var slow = await f.Ok("shell", new { command = "Start-Sleep 20", timeout = 2 });
        Assert.Contains("TIMED OUT", slow);
    }

    [Fact]
    public async Task File_roundtrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "winmcp-file-test");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        var p = Path.Combine(dir, "a.txt");
        Assert.Contains("created", await f.Ok("file", new { action = "write", path = p, content = "line1\nΓραμμή 2\n" }));
        Assert.Contains("Γραμμή 2", await f.Ok("file", new { action = "read", path = p }));
        await f.Ok("file", new { action = "copy", path = p, destination = Path.Combine(dir, "b.txt") });
        await f.Ok("file", new { action = "move", path = Path.Combine(dir, "b.txt"), destination = Path.Combine(dir, "sub", "c.txt") });
        var list = await f.Ok("file", new { action = "list", path = dir, recursive = true });
        Assert.Contains(@"sub\c.txt", list);
        Assert.Contains(@"sub\c.txt", await f.Ok("file", new { action = "search", path = dir, contains = "Γραμμή" }));
        Assert.Contains("bytes", await f.Ok("file", new { action = "info", path = p }));
        var (t, err, _) = await f.Call("file", new { action = "delete", path = dir });
        Assert.True(err); Assert.Contains("recursive", t);
        await f.Ok("file", new { action = "delete", path = dir, recursive = true });
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task Registry_roundtrip()
    {
        const string key = @"HKCU\Software\WinMcpTest";
        await f.Ok("registry", new { action = "set", path = key, name = "Greeting", data = "Γειά" });
        await f.Ok("registry", new { action = "set", path = key, name = "Count", data = "0x10", type = "dword" });
        Assert.Contains("Γειά", await f.Ok("registry", new { action = "get", path = key, name = "Greeting" }));
        Assert.Contains("16 (0x10)", await f.Ok("registry", new { action = "get", path = key, name = "Count" }));
        Assert.Contains("2 values", await f.Ok("registry", new { action = "list", path = key }));
        await f.Ok("registry", new { action = "delete", path = key, name = "Count" });
        await f.Ok("registry", new { action = "delete", path = key });
        var (t, err, _) = await f.Call("registry", new { action = "get", path = key });
        Assert.True(err); Assert.Contains("NOT_FOUND", t);
    }

    [Fact]
    public async Task Process_list_and_kill()
    {
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        Assert.Contains(p.Id.ToString(), await f.Ok("process", new { action = "list", filter = "PING" }));
        Assert.Contains("killed", await f.Ok("process", new { action = "kill", pid = p.Id }));
        Assert.True(p.WaitForExit(3000));
    }

    [Fact]
    public async Task Clipboard_roundtrip_unicode()
    {
        await f.Ok("clipboard", new { action = "set", text = "Καλησπέρα 🌙 clipboard" });
        Assert.Contains("Καλησπέρα 🌙 clipboard", await f.Ok("clipboard", new { action = "get" }));
    }

    [Fact]
    public async Task Notify_shows_toast_or_explains_why_not()
    {
        var (t, err, _) = await f.Call("notify", new { title = "WinMcp test", message = "Γειά σου", silent = true });
        Assert.True(!err || t.Contains("blocked") || t.Contains("Notifications"), t);
    }

    [Fact]
    public async Task Timed_and_event_waits()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await f.Ok("wait", new { seconds = 0.3 });
        Assert.InRange(sw.ElapsedMilliseconds, 250, 3000);
        var (t, err, _) = await f.Call("wait", new { until = "window_open", name = "no such window 12345", timeout = 0.5 });
        Assert.True(err); Assert.Contains("TIMEOUT", t);
    }

    [Fact]
    public async Task Bad_arguments_give_clear_errors()
    {
        var (t, err, _) = await f.Call("click", new { x = 999999, y = 5 });
        Assert.True(err); Assert.Contains("outside the screen", t);
        (t, err, _) = await f.Call("shortcut", new { keys = "ctrl+banana" });
        Assert.True(err); Assert.Contains("Unknown key", t);
        (t, err, _) = await f.Call("snapshot", new { window = "no window has this title 98765" });
        Assert.True(err); Assert.Contains("WINDOW_NOT_FOUND", t);
    }

    [Fact]
    public async Task Excluded_tools_are_not_registered()
    {
        await using var c = await ServerFixture.Connect(f.Exe, "--exclude-tools", "system,clipboard", "--log-file", Path.Combine(Path.GetTempPath(), "winmcp-exclude.log"), "--stop-hotkey", "none");
        var names = (await c.ListToolsAsync()).Select(t => t.Name).ToList();
        Assert.DoesNotContain("shell", names);
        Assert.DoesNotContain("registry", names);
        Assert.DoesNotContain("clipboard", names);
        Assert.Contains("snapshot", names);
    }

    [Fact]
    public async Task Http_transport_requires_bearer_token()
    {
        const int port = 18765;
        const string token = "test-token-123";
        var psi = new System.Diagnostics.ProcessStartInfo(f.Exe, $"--http --port {port} --token {token} --stop-hotkey none --log-file \"{Path.Combine(Path.GetTempPath(), "winmcp-http.log")}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        using var server = System.Diagnostics.Process.Start(psi)!;
        try
        {
            using var http = new HttpClient();
            var url = $"http://127.0.0.1:{port}/mcp";
            HttpResponseMessage? r = null;
            for (int i = 0; i < 50; i++)
            {
                try { r = await http.PostAsync(url, new StringContent("{}", System.Text.Encoding.UTF8, "application/json")); break; }
                catch (HttpRequestException) { await Task.Delay(200); }
            }
            Assert.NotNull(r);
            Assert.Equal(HttpStatusCode.Unauthorized, r!.StatusCode);

            var bad = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent("{}") };
            bad.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(bad)).StatusCode);

            var evil = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent("{}") };
            evil.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            evil.Headers.Add("Origin", "https://evil.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(evil)).StatusCode);

            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(url), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token },
            });
            await using var client = await McpClient.CreateAsync(transport);
            var tools = await client.ListToolsAsync();
            Assert.Contains(tools, t => t.Name == "snapshot");
            var res = await client.CallToolAsync("displays", new Dictionary<string, object?>());
            Assert.NotEqual(true, res.IsError);
        }
        finally { try { server.Kill(true); } catch { } }
    }
}
