using WinMcp.Automation;
using WinMcp.Config;
using WinMcp.Native;
using WinMcp.Safety;
using WinMcp.Server;
using WinMcp.Sys;
using WinMcp.Tools;
using WinMcp.Util;

namespace WinMcp;

public static class Program
{
    private const string Help = """
        winmcp - Windows desktop automation MCP server

        usage:
          winmcp [options]                 run the MCP server on stdio (what MCP clients launch)
          winmcp --http [options]          run the streamable HTTP server (http://127.0.0.1:8765/mcp, bearer token)
          winmcp install [--elevated] [options]
                                           copy to %LOCALAPPDATA%\Programs\WinMcp and start the HTTP server at logon
                                           (--elevated: run with highest privileges so admin windows can be automated)
          winmcp uninstall                 remove the logon task
          winmcp config                    print client config snippets and the HTTP token
          winmcp tools                     list tool names
          winmcp diag snap [window]        print a snapshot with timing (troubleshooting)
          winmcp diag ocr <window|x,y,w,h> compare OCR scales on a window/region (troubleshooting)

        options:
          --port N  --bind ADDR  --allow-remote  --token TOKEN
          --exclude-tools shell,registry   (groups: system, input, vision)
          --confirm-destructive            ask before close/delete/kill/shell/registry writes
          --no-highlight  --stop-hotkey ctrl+alt+shift+s  --max-nodes N
          --log-file PATH  --verbose
          --standalone    in stdio mode, do not hand off to a running WinMcp HTTP server
        config file: %APPDATA%\WinMcp\config.json (same names in snake_case)
        """;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "-h": case "--help": case "help": case "/?": Console.WriteLine(Help); return 0;
                case "--version": case "version": Console.WriteLine(ServerHost.Version); return 0;
                case "install": Log.Init(null, false, false); return Installer.Install(args[1..]);
                case "uninstall": return Installer.Uninstall();
                case "diag": Log.Init(null, true, true); return Diag.Run(args[1..]);
                case "config":
                {
                    var o = Options.Load();
                    var exe = Environment.ProcessPath ?? "winmcp.exe";
                    Console.WriteLine(Installer.Snippets(exe, o.Port, o.EnsureToken()));
                    return 0;
                }
                case "tools":
                    foreach (var t in ServerHost.CreateTools(Array.Empty<string>())) Console.WriteLine($"{t.ProtocolTool.Name}: {t.ProtocolTool.Description}");
                    return 0;
            }
        }

        var opts = Options.Load();
        List<string> rest;
        try { rest = opts.Apply(args); }
        catch (ToolError e) { Console.Error.WriteLine(e.Message); return 2; }
        if (rest.Count > 0) { Console.Error.WriteLine($"Unknown argument(s): {string.Join(" ", rest)}\n\n{Help}"); return 2; }

        Log.Init(opts.LogFile, opts.Verbose, stderr: false);
        Log.Info($"winmcp {ServerHost.Version} starting: transport={opts.Transport} pid={Environment.ProcessId} integrity={Integrity.Describe(Integrity.OfProcess((uint)Environment.ProcessId) ?? 0)}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Debug("unobserved: " + e.Exception.Message); e.SetObserved(); };

        if (!opts.Transport.Equals("http", StringComparison.OrdinalIgnoreCase) && !opts.Standalone
            && await SharedProxy.TryConnectAsync(opts) is { } proxy)
        {
            await using (proxy) return await proxy.RunAsync(opts);
        }

        R.Opt = opts;
        Snapshotter.Instance.DefaultMaxNodes = Math.Clamp(opts.MaxNodes, 20, 5000);
        Highlighter.Enabled = opts.Highlight;
        Highlighter.DurationMs = opts.HighlightMs;
        Confirm.Required = opts.ConfirmDestructive;
        Confirm.TimeoutSeconds = opts.ConfirmTimeoutSeconds;
        MessageThread.Instance.Start();
        try { EmergencyStop.Register(opts.StopHotkey); } catch (Exception e) { Log.Warn("stop hotkey: " + e.Message); }

        var tools = ServerHost.CreateTools(opts.ExcludeTools);
        try
        {
            return opts.Transport.Equals("http", StringComparison.OrdinalIgnoreCase)
                ? await ServerHost.RunHttpAsync(opts, tools)
                : await ServerHost.RunStdioAsync(opts, tools);
        }
        catch (Exception e)
        {
            Log.Error("server stopped", e);
            Console.Error.WriteLine("winmcp: " + e.Message);
            return 1;
        }
    }
}
