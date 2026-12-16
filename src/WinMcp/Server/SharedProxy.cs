using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using WinMcp.Config;
using WinMcp.Util;

namespace WinMcp.Server;

/// <summary>
/// Stdio front end for an already running WinMcp HTTP server (the logon task), so every agent shares one process:
/// one emergency-stop hotkey, one element-id registry, and actions that take turns on the one mouse and keyboard.
/// </summary>
public sealed class SharedProxy : IAsyncDisposable
{
    public const string Title = "WinMcp desktop automation (shared server)";
    private readonly Uri _endpoint;
    private readonly string _token;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private McpClient? _client;

    private SharedProxy(Uri endpoint, string token) { _endpoint = endpoint; _token = token; }

    /// <summary>Returns a connected proxy when a WinMcp HTTP server answers on the configured port, otherwise null.</summary>
    public static async Task<SharedProxy?> TryConnectAsync(Options opts)
    {
        var token = opts.Token ?? Environment.GetEnvironmentVariable("WINMCP_TOKEN");
        if (string.IsNullOrWhiteSpace(token) || !ServerHost.OwnHttpServerRunning(opts.Port)) return null;
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(300);
            await tcp.ConnectAsync(IPAddress.Loopback, opts.Port, cts.Token);
        }
        catch { return null; }
        var p = new SharedProxy(new Uri($"http://127.0.0.1:{opts.Port}/mcp"), token.Trim());
        try
        {
            await p.ClientAsync(CancellationToken.None);
            return p;
        }
        catch (Exception e)
        {
            Log.Warn($"port {opts.Port} is open but no WinMcp server accepted the connection ({e.Message}); running standalone");
            await p.DisposeAsync();
            return null;
        }
    }

    public async Task<int> RunAsync(Options opts)
    {
        var excluded = ServerHost.ExpandExclusions(opts.ExcludeTools);
        var instructions = (await ClientAsync(CancellationToken.None)).ServerInstructions ?? ServerHost.Instructions;
        var builder = Host.CreateApplicationBuilder(Array.Empty<string>());
        builder.Logging.ClearProviders();
        builder.Services.AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "winmcp", Title = Title, Version = ServerHost.Version };
                o.ServerInstructions = instructions;
            })
            .WithStdioServerTransport()
            .WithListToolsHandler(async (ctx, ct) =>
            {
                var r = await WithReconnect(async (c, t) => await c.ListToolsAsync(new ListToolsRequestParams { Cursor = ctx.Params?.Cursor }, t), true, ct);
                r.Tools = r.Tools.Where(t => !excluded.Contains(t.Name)).ToList();
                return r;
            })
            .WithCallToolHandler(async (ctx, ct) =>
            {
                var name = ctx.Params?.Name ?? "";
                if (excluded.Contains(name)) return Error($"ERROR {ErrorCodes.InvalidArgument}: tool '{name}' is excluded.");
                var args = new CallToolRequestParams { Name = name, Arguments = ctx.Params?.Arguments };
                try { return await WithReconnect(async (c, t) => await c.CallToolAsync(args, t), false, ct); }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    Log.Warn($"shared server call {name} failed: {e.Message}");
                    return Error($"ERROR SHARED_SERVER_UNAVAILABLE: the shared WinMcp server at {_endpoint} did not answer ({e.Message}). " +
                                 "Ask the user to start it (Task Scheduler task 'WinMcp'), then retry.");
                }
            });
        using var host = builder.Build();
        Log.Info($"stdio proxy to shared server {_endpoint} ready");
        await host.RunAsync();
        return 0;
    }

    private static CallToolResult Error(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };

    private async Task<McpClient> ClientAsync(CancellationToken ct)
    {
        if (_client is { } existing) return existing;
        await _connectLock.WaitAsync(ct);
        try
        {
            if (_client != null) return _client;
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = _endpoint,
                Name = "winmcp-shared",
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + _token },
                ConnectionTimeout = TimeSpan.FromSeconds(5),
            }, new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, null, ownsHttpClient: true); // tool calls (wait, shell) can run longer than HttpClient's 100 s default
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var options = new McpClientOptions { ClientInfo = new Implementation { Name = "winmcp-stdio-proxy", Version = ServerHost.Version } };
            return _client = await McpClient.CreateAsync(transport, options, cancellationToken: cts.Token);
        }
        finally { _connectLock.Release(); }
    }

    /// <summary>Runs fn; when the server restarted or dropped the session, reconnects and retries once if the call cannot have run.</summary>
    private async Task<T> WithReconnect<T>(Func<McpClient, CancellationToken, Task<T>> fn, bool idempotent, CancellationToken ct)
    {
        var c = await ClientAsync(ct);
        try { return await fn(c, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested && (idempotent || NotExecuted(e)))
        {
            Log.Info($"shared server connection lost ({e.Message}); reconnecting");
            await DropAsync(c);
            return await fn(await ClientAsync(ct), ct);
        }
    }

    private static bool NotExecuted(Exception? e)
    {
        for (; e != null; e = e.InnerException)
            if (e is HttpRequestException h && (h.StatusCode == HttpStatusCode.NotFound || h.HttpRequestError == HttpRequestError.ConnectionError))
                return true;
        return false;
    }

    private async Task DropAsync(McpClient failed)
    {
        await _connectLock.WaitAsync();
        try { if (_client == failed) _client = null; }
        finally { _connectLock.Release(); }
        try { await failed.DisposeAsync(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client != null) { try { await _client.DisposeAsync(); } catch { } }
        _connectLock.Dispose();
    }
}
