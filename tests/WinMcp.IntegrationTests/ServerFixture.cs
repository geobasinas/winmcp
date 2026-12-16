using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace WinMcp.IntegrationTests;

/// <summary>Starts winmcp.exe over stdio once for the whole run (like Claude Code / Codex would) and records snapshot metrics.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    public McpClient Client { get; private set; } = null!;
    public static string RepoRoot { get; } = FindRepoRoot();
    public string Exe { get; } = FindExe();
    public static readonly List<string> Metrics = new();

    private static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    public static string FindExe()
    {
        var env = Environment.GetEnvironmentVariable("WINMCP_EXE");
        if (!string.IsNullOrEmpty(env)) return env;
        var bin = Path.Combine(RepoRoot, "src", "WinMcp", "bin");
        var exe = Directory.Exists(bin)
            ? Directory.GetFiles(bin, "winmcp.exe", SearchOption.AllDirectories).Where(p => !p.Contains("publish")).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        return exe ?? throw new InvalidOperationException("Build src/WinMcp first or set WINMCP_EXE.");
    }

    public async Task InitializeAsync()
    {
        Client = await Connect(Exe, "--standalone", "--no-highlight", "--log-file", Path.Combine(RepoRoot, "TestResults", "winmcp-integration.log"), "--verbose");
    }

    public static async Task<McpClient> Connect(string exe, params string[] args)
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions { Name = "winmcp", Command = exe, Arguments = args, ShutdownTimeout = TimeSpan.FromSeconds(3) });
        return await McpClient.CreateAsync(transport);
    }

    public async Task DisposeAsync()
    {
        await Client.DisposeAsync();
        if (Metrics.Count > 0)
        {
            var dir = Path.Combine(RepoRoot, "TestResults");
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.AppendLine("| App | Cold ms | Warm ms (median of 5) | Elements | Chars | ~Tokens |");
            sb.AppendLine("|---|---|---|---|---|---|");
            lock (Metrics) foreach (var m in Metrics) sb.AppendLine(m);
            File.WriteAllText(Path.Combine(dir, "snapshot-metrics.md"), sb.ToString());
        }
    }

    public async Task<(string Text, bool Error, CallToolResult Raw)> Call(string tool, object? args = null, int timeoutSec = 60)
    {
        var dict = args == null ? new Dictionary<string, object?>()
            : args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        var r = await Client.CallToolAsync(tool, dict!, cancellationToken: cts.Token);
        var text = string.Join("\n", r.Content.OfType<TextContentBlock>().Select(t => t.Text));
        return (text, r.IsError == true, r);
    }

    public async Task<string> Ok(string tool, object? args = null, int timeoutSec = 60)
    {
        var (text, err, _) = await Call(tool, args, timeoutSec);
        Assert.False(err, $"{tool} failed: {text}");
        return text;
    }

    /// <summary>Takes one cold and five warm snapshots, records time and size, returns the last text.</summary>
    public async Task<string> Measure(string app, object args)
    {
        var times = new List<double>();
        string text = "";
        for (int i = 0; i < 6; i++)
        {
            var sw = Stopwatch.StartNew();
            text = await Ok("snapshot", args);
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        var warm = times.Skip(1).OrderBy(t => t).ToList();
        var elements = Regex.Matches(text, @"^\s*\[\d+\]", RegexOptions.Multiline).Count;
        lock (Metrics) Metrics.Add($"| {app} | {times[0]:0} | {warm[2]:0} | {elements} | {text.Length} | {text.Length / 4} |");
        Console.WriteLine($"{app}: cold {times[0]:0} ms, warm {warm[2]:0} ms, {elements} elements, {text.Length} chars\n{text}");
        return text;
    }

    /// <summary>Saves a screenshot and snapshot of a window for failure analysis; returns the snapshot text.</summary>
    public async Task<string> Evidence(string window, string label)
    {
        var dir = Path.Combine(RepoRoot, "TestResults");
        Directory.CreateDirectory(dir);
        var (shot, _, raw) = await Call("screenshot", new { window, format = "png" });
        foreach (var img in raw.Content.OfType<ImageContentBlock>()) File.WriteAllBytes(Path.Combine(dir, label + ".png"), img.DecodedData.ToArray());
        var (snap, _, _) = await Call("snapshot", new { window });
        var (disp, _, _) = await Call("displays");
        return $"{shot}\n{snap}\n{disp}";
    }

    public static string Handle(string text) => Regex.Match(text, @"0x[0-9A-F]+").Value;

    /// <summary>Finds the id of the first line matching role and name pattern.</summary>
    public static int Id(string snapshot, string role, string namePattern)
    {
        var m = Regex.Match(snapshot, $@"\[(\d+)\] {role} ""{namePattern}""", RegexOptions.Multiline);
        Assert.True(m.Success, $"no {role} \"{namePattern}\" in:\n{snapshot}");
        return int.Parse(m.Groups[1].Value);
    }

    public static int? TryId(string snapshot, string role, string namePattern)
    {
        var m = Regex.Match(snapshot, $@"\[(\d+)\] {role} ""{namePattern}""", RegexOptions.Multiline);
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    public static string? LineOf(string snapshot, int id) => snapshot.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith($"[{id}] "));
}

[CollectionDefinition("desktop")]
public class DesktopCollection : ICollectionFixture<ServerFixture> { }
