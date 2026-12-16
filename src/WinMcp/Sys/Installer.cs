using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using WinMcp.Util;

namespace WinMcp.Sys;

/// <summary>
/// install / uninstall: copies the exe to %LOCALAPPDATA%\Programs\WinMcp and registers a Task Scheduler logon task
/// (through the Task Scheduler COM API) that starts the HTTP server. --elevated registers it with highest privileges
/// so it can automate administrator windows.
/// </summary>
public static class Installer
{
    public const string TaskName = "WinMcp";

    public static int Install(string[] args)
    {
        bool elevated = args.Contains("--elevated");
        bool noTask = args.Contains("--no-task");
        if (elevated && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Console.Error.WriteLine("--elevated needs an administrator prompt. Restarting elevated (accept the UAC prompt)...");
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            psi.ArgumentList.Add("install");
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--requested-by");
            psi.ArgumentList.Add(WindowsIdentity.GetCurrent().User!.Value);
            try { using var p = Process.Start(psi); p?.WaitForExit(); return p?.ExitCode ?? 1; }
            catch (Exception e) { Console.Error.WriteLine("Elevation cancelled: " + e.Message); return 1; }
        }

        int rb = Array.IndexOf(args, "--requested-by");
        if (rb >= 0)
        {
            // UAC with another account's credentials elevates as that account; its task would never start for this user.
            if (rb + 1 >= args.Length || args[rb + 1] != WindowsIdentity.GetCurrent().User!.Value)
            {
                Console.Error.WriteLine("--elevated must be run from an administrator account: the UAC prompt was answered with a different account, so the task would not start at your logon. Nothing was installed.");
                return 1;
            }
            args = args.Where((_, i) => i != rb && i != rb + 1).ToArray();
        }

        var src = Environment.ProcessPath ?? throw new InvalidOperationException("unknown exe path");
        // An elevated task must not run an exe that non-elevated processes can replace.
        var installDir = elevated ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinMcp") : Paths.InstallDir;
        Directory.CreateDirectory(installDir);
        var dst = Path.Combine(installDir, "winmcp.exe");
        if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
        {
            StopTask();
            foreach (var p in Process.GetProcessesByName("winmcp")) { try { if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, dst, StringComparison.OrdinalIgnoreCase)) p.Kill(); } catch { } }
            Thread.Sleep(300);
            File.Copy(src, dst, true);
        }
        Console.WriteLine($"Installed {dst}");

        var opts = Config.Options.Load();
        var serverArgs = args.Where(a => a is not ("--elevated" or "--no-task" or "install")).ToList();
        // The task gets the server flags on its command line; config.json only receives the token,
        // so stdio clients that launch winmcp.exe keep their own defaults.
        opts.Apply(serverArgs.ToArray());
        var token = opts.EnsureToken();
        Console.WriteLine($"Config: {Paths.ConfigFile}");

        if (!noTask)
        {
            RegisterTask(dst, "--http " + string.Join(' ', serverArgs.Select(Quote)), elevated);
            Console.WriteLine($"Registered logon task '{TaskName}'{(elevated ? " (highest privileges)" : "")}; started it now.");
            RunTask();
        }
        Console.WriteLine();
        Console.WriteLine($"HTTP endpoint: http://{(opts.IsLocalBind ? "127.0.0.1" : opts.Bind)}:{opts.Port}/mcp");
        Console.WriteLine($"Bearer token:  {token}");
        Console.WriteLine($"Logs:          {Path.Combine(Paths.DataDir, "logs")}");
        Console.WriteLine();
        Console.WriteLine(Snippets(dst, opts.Port, token));
        return 0;
    }

    public static int Uninstall()
    {
        StopTask();
        try
        {
            dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            svc.Connect();
            svc.GetFolder("\\").DeleteTask(TaskName, 0);
            Console.WriteLine($"Removed task '{TaskName}'.");
        }
        catch (Exception e) { Console.WriteLine($"No task removed ({e.Message})."); }
        Console.WriteLine($"Files remain in {Paths.InstallDir} and settings in {Paths.ConfigDir}; delete them if you no longer need them.");
        return 0;
    }

    private static string Quote(string a) => a.Contains(' ') ? "\"" + a + "\"" : a;

    private static void RegisterTask(string exe, string arguments, bool elevated)
    {
        var user = WindowsIdentity.GetCurrent().Name;
        string esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>WinMcp desktop automation MCP server (HTTP, localhost)</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{esc(user)}</UserId></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>{esc(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>{(elevated ? "HighestAvailable" : "LeastPrivilege")}</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority>
    <RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>
  </Settings>
  <Actions Context=""Author""><Exec><Command>{esc(exe)}</Command><Arguments>{esc(arguments.Trim())}</Arguments><WorkingDirectory>{esc(Path.GetDirectoryName(exe)!)}</WorkingDirectory></Exec></Actions>
</Task>";
        dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        svc.Connect();
        dynamic folder = svc.GetFolder("\\");
        folder.RegisterTask(TaskName, xml, 6 /* TASK_CREATE_OR_UPDATE */, null, null, 3 /* TASK_LOGON_INTERACTIVE_TOKEN */, null);
    }

    private static void RunTask()
    {
        try { dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!; svc.Connect(); svc.GetFolder("\\").GetTask(TaskName).Run(null); }
        catch (Exception e) { Console.Error.WriteLine("Could not start the task now: " + e.Message); }
    }

    private static void StopTask()
    {
        try { dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!; svc.Connect(); svc.GetFolder("\\").GetTask(TaskName).Stop(0); } catch { }
    }

    public static string Snippets(string exe, int port, string token)
    {
        var jexe = exe.Replace("\\", "\\\\");
        var sb = new StringBuilder();
        sb.AppendLine("Claude Code (stdio):");
        sb.AppendLine($"  claude mcp add winmcp -- \"{exe}\"");
        sb.AppendLine("Claude Code (HTTP, uses the running task):");
        sb.AppendLine($"  claude mcp add --transport http winmcp http://127.0.0.1:{port}/mcp --header \"Authorization: Bearer {token}\"");
        sb.AppendLine("Codex CLI (~/.codex/config.toml):");
        sb.AppendLine("  [mcp_servers.winmcp]");
        sb.AppendLine($"  command = '{exe}'");
        sb.AppendLine("Gemini CLI (~/.gemini/settings.json):");
        sb.AppendLine($"  {{ \"mcpServers\": {{ \"winmcp\": {{ \"command\": \"{jexe}\" }} }} }}");
        sb.AppendLine("  or HTTP:");
        sb.AppendLine($"  {{ \"mcpServers\": {{ \"winmcp\": {{ \"httpUrl\": \"http://127.0.0.1:{port}/mcp\", \"headers\": {{ \"Authorization\": \"Bearer {token}\" }} }} }} }}");
        return sb.ToString();
    }
}
