using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WinMcp.Config;
using WinMcp.Tools;
using WinMcp.Util;

namespace WinMcp.Server;

public static class ServerHost
{
    public static string Version => typeof(ServerHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "1.0.0";

    public const string Instructions =
        "Windows desktop automation. Loop: snapshot (foreground window by default) → act on [id]s with click/type/fill/select/scroll/move → read the short result, " +
        "which already lists UI changes (opened dialogs/menus, changed elements), so a new snapshot is often unnecessary. Use fill for whole forms in one call. " +
        "Coordinates are physical screen pixels everywhere. Use screenshot/ocr only for things the tree cannot show. " +
        "STALE_ELEMENT/UNKNOWN_ID → take a new snapshot. AUTOMATION_STOPPED → the user pressed the stop hotkey: stop and ask. ELEVATED_TARGET → ask the user to do that step.";

    private static readonly Dictionary<string, string[]> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["system"] = new[] { "shell", "file", "registry", "process" },
        ["input"] = new[] { "click", "type", "scroll", "move", "shortcut", "select", "fill" },
        ["vision"] = new[] { "screenshot", "ocr" },
    };

    /// <summary>Session-local marker of a running HTTP server, so stdio launches only hand the token to a server started in this logon session.</summary>
    private static string MarkerName(int port) => $@"Local\WinMcp.Http.{port}";

    public static bool OwnHttpServerRunning(int port)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(MarkerName(port), out var h)) return false;
            h.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; } // created by an elevated server in this session
    }

    public static HashSet<string> ExpandExclusions(IEnumerable<string> exclude)
    {
        var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in exclude) { if (Groups.TryGetValue(e, out var g)) s.UnionWith(g); else s.Add(e); }
        return s;
    }

    public static List<McpServerTool> CreateTools(IEnumerable<string> exclude)
    {
        var all = new List<(string Name, MethodInfo M)>();
        foreach (var type in new[] { typeof(PerceptionTools), typeof(ActionTools), typeof(SystemTools) })
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                if (m.GetCustomAttribute<McpServerToolAttribute>() is { } a) all.Add((a.Name ?? m.Name, m));
        var names = all.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in exclude)
        {
            if (Groups.TryGetValue(e, out var g)) excluded.UnionWith(g);
            else if (names.Contains(e)) excluded.Add(e);
            else Log.Warn($"--exclude-tools: unknown tool '{e}' (known: {string.Join(", ", names)}, groups: {string.Join(", ", Groups.Keys)})");
        }
        if (excluded.Count > 0) Log.Info("excluded tools: " + string.Join(", ", excluded));
        return all.Where(a => !excluded.Contains(a.Name)).Select(a => McpServerTool.Create(a.M, (object?)null, null)).ToList();
    }

    private static void ConfigureMcp(McpServerOptions o)
    {
        o.ServerInfo = new Implementation { Name = "winmcp", Title = "WinMcp desktop automation", Version = Version };
        o.ServerInstructions = Instructions;
    }

    public static async Task<int> RunStdioAsync(Options opts, List<McpServerTool> tools)
    {
        var builder = Host.CreateApplicationBuilder(Array.Empty<string>());
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FileLoggerProvider());
        builder.Logging.SetMinimumLevel(opts.Verbose ? LogLevel.Debug : LogLevel.Warning);
        builder.Services.AddMcpServer(ConfigureMcp).WithStdioServerTransport().WithTools(tools);
        using var host = builder.Build();
        Log.Info($"winmcp {Version} stdio server ready ({tools.Count} tools)");
        await host.RunAsync();
        return 0;
    }

    public static async Task<int> RunHttpAsync(Options opts, List<McpServerTool> tools)
    {
        if (!opts.IsLocalBind && !opts.AllowNonLocal)
        {
            Console.Error.WriteLine($"Refusing to bind to {opts.Bind}: the server can control this PC. Pass --allow-remote if you really want that (keep the bearer token secret).");
            return 2;
        }
        var token = opts.EnsureToken();
        var tokenBytes = Encoding.UTF8.GetBytes("Bearer " + token);
        var builder = WebApplication.CreateSlimBuilder(Array.Empty<string>());
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FileLoggerProvider());
        builder.Logging.SetMinimumLevel(opts.Verbose ? LogLevel.Debug : LogLevel.Warning);
        var host = opts.Bind is "localhost" ? "127.0.0.1" : opts.Bind.Contains(':') && !opts.Bind.StartsWith('[') ? $"[{opts.Bind}]" : opts.Bind;
        builder.WebHost.UseUrls($"http://{host}:{opts.Port}");
        builder.Services.AddMcpServer(ConfigureMcp).WithHttpTransport().WithTools(tools);
        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            // DNS-rebinding guard: browsers send Origin; only local origins may talk to a local server.
            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !opts.AllowNonLocal && !IsLocalOrigin(origin))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsync("forbidden origin");
                return;
            }
            var auth = Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString());
            if (!CryptographicOperations.FixedTimeEquals(auth, tokenBytes))
            {
                Log.Warn($"HTTP 401 from {ctx.Connection.RemoteIpAddress} {ctx.Request.Method} {ctx.Request.Path}");
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                ctx.Response.Headers.WWWAuthenticate = "Bearer";
                await ctx.Response.WriteAsync("missing or wrong bearer token");
                return;
            }
            await next();
        });
        app.MapMcp("/mcp");
        using var marker = new EventWaitHandle(false, EventResetMode.ManualReset, MarkerName(opts.Port));
        Log.Info($"winmcp {Version} HTTP server on http://{host}:{opts.Port}/mcp ({tools.Count} tools)");
        Console.Error.WriteLine($"winmcp {Version} listening on http://{host}:{opts.Port}/mcp (bearer token in {Paths.ConfigFile}); logs: {Log.CurrentFile}");
        await app.RunAsync();
        return 0;
    }

    private static bool IsLocalOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var u)) return false;
        return u.IsLoopback || u.Host is "localhost" or "127.0.0.1" or "[::1]";
    }

    private sealed class FileLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName);
        public void Dispose() { }
    }

    private sealed class FileLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
        {
            var msg = $"[{category}] {fmt(state, ex)}";
            if (level >= LogLevel.Error) Util.Log.Error(msg, ex);
            else if (level >= LogLevel.Warning) Util.Log.Warn(msg);
            else if (level >= LogLevel.Information) Util.Log.Info(msg);
            else Util.Log.Debug(msg);
        }
    }
}
