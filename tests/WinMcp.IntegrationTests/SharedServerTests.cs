using System.Diagnostics;
using System.Net.Sockets;
using ModelContextProtocol.Client;

namespace WinMcp.IntegrationTests;

/// <summary>Two stdio clients hand off to one running HTTP server and share it.</summary>
[Collection("desktop")]
public class SharedServerTests(ServerFixture f)
{
    private const int Port = 18767;
    private const string Token = "shared-test-token";

    private Process StartHttp()
    {
        var log = Path.Combine(ServerFixture.RepoRoot, "TestResults", "winmcp-shared-http.log");
        var p = Process.Start(new ProcessStartInfo(f.Exe) { ArgumentList = { "--http", "--port", $"{Port}", "--token", Token, "--no-highlight", "--log-file", log }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            try { using var tcp = new TcpClient(); tcp.Connect("127.0.0.1", Port); return p; } catch { Thread.Sleep(100); }
        }
        p.Kill();
        throw new InvalidOperationException("HTTP server did not start");
    }

    private Task<McpClient> Proxy(string name) => ServerFixture.Connect(f.Exe, "--port", $"{Port}", "--token", Token, "--log-file",
        Path.Combine(ServerFixture.RepoRoot, "TestResults", $"winmcp-shared-{name}.log"));

    private static async Task<(string Text, bool Error)> Call(McpClient c, string tool, Dictionary<string, object?>? args = null)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var r = await c.CallToolAsync(tool, args ?? new(), cancellationToken: cts.Token);
        return (string.Join("\n", r.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(t => t.Text)), r.IsError == true);
    }

    [Fact]
    public async Task Stdio_clients_share_a_running_http_server()
    {
        var http = StartHttp();
        try
        {
            await using var a = await Proxy("a");
            await using var b = await Proxy("b");
            Assert.Equal("WinMcp desktop automation (shared server)", a.ServerInfo!.Title);
            Assert.Equal(20, (await b.ListToolsAsync()).Count);

            // Both agents at once: reads and actions all succeed (actions take turns inside the server).
            var results = await Task.WhenAll(
                Call(a, "displays"), Call(b, "displays"),
                Call(a, "move", new() { ["x"] = 200, ["y"] = 200 }), Call(b, "move", new() { ["x"] = 300, ["y"] = 300 }),
                Call(a, "snapshot"), Call(b, "snapshot"));
            foreach (var (text, err) in results) Assert.False(err, text);

            // The server restarts (new sessions): the proxy reconnects by itself.
            http.Kill(); http.WaitForExit();
            http = StartHttp();
            var (t1, e1) = await Call(a, "displays");
            Assert.False(e1, t1);

            // The server is gone: a clear error instead of a hang.
            http.Kill(); http.WaitForExit();
            var (t2, e2) = await Call(b, "displays");
            Assert.True(e2);
            Assert.Contains("SHARED_SERVER_UNAVAILABLE", t2);
        }
        finally { try { http.Kill(); } catch { } }
    }

    [Fact]
    public async Task Standalone_flag_and_missing_server_run_locally()
    {
        await using var c = await ServerFixture.Connect(f.Exe, "--port", "18799", "--token", Token, "--no-highlight");
        Assert.Equal("WinMcp desktop automation", c.ServerInfo!.Title);
    }
}
