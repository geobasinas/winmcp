using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WinMcp.Native;
using WinMcp.Sys;
using WinMcp.Util;

namespace WinMcp.Tools;

[McpServerToolType]
public static class SystemTools
{
    [McpServerTool(Name = "app", OpenWorld = false)]
    [Description("Apps and windows. action: launch (Start Menu name in any UI language, path, URL or shell: target), focus (switch to a window), list (open windows), " +
                 "list_apps (search the Start Menu), minimize, maximize, restore, close, move (x/y and/or width/height in screen pixels).")]
    public static Task<CallToolResult> App(
        [Description("launch | focus | list | list_apps | minimize | maximize | restore | close | move")] string action,
        [Description("App name or path for launch / list_apps; window title for the other actions")] string? name = null,
        [Description(R.WinDesc + " (alternative to name)")] string? window = null,
        [Description("Command-line arguments for launch")] string? args = null,
        int? x = null, int? y = null, int? width = null, int? height = null,
        CancellationToken ct = default)
        => R.Text("app", async c =>
        {
            action = (action ?? "").Trim().ToLowerInvariant();
            WinInfo Win() => WindowFinder.Resolve(window ?? name);
            switch (action)
            {
                case "launch":
                case "open":
                case "start":
                    if (string.IsNullOrWhiteSpace(name)) throw new ToolError(ErrorCodes.InvalidArgument, "name is required");
                    return await Task.Run(() => Apps.Launch(name, args, 10000, out _), c);
                case "list_apps":
                {
                    var list = string.IsNullOrWhiteSpace(name) ? StartMenu.List().OrderBy(a => a.Name).Take(300).ToList() : StartMenu.Search(name, 25);
                    if (list.Count == 0) return $"no Start Menu app matches {Text.Quote(name ?? "")}";
                    return $"{list.Count} apps:\n" + string.Join("\n", list.Select(a => a.Name));
                }
                case "list": return Apps.ListWindows();
                case "focus":
                case "switch": return Apps.Focus_(Win());
                case "minimize":
                case "maximize":
                case "restore": return Apps.SetState(Win(), action);
                case "close":
                {
                    var w = Win();
                    await R.ConfirmAsync($"Close window {w.Short()}", c);
                    return Apps.Close(w);
                }
                case "move":
                case "resize":
                    if (x == null && y == null && width == null && height == null) throw new ToolError(ErrorCodes.InvalidArgument, "give x/y and/or width/height");
                    return Apps.Place(Win(), x, y, width, height);
                default: throw new ToolError(ErrorCodes.InvalidArgument, "unknown action; use launch, focus, list, list_apps, minimize, maximize, restore, close or move");
            }
        }, ct);

    [McpServerTool(Name = "shell", Destructive = true, OpenWorld = true)]
    [Description("Run a PowerShell command (Windows PowerShell 5.1, no profile) and return its output and exit code. Killed after the timeout.")]
    public static Task<CallToolResult> Shell(
        [Description("PowerShell command or script")] string command,
        [Description("Timeout in seconds (default 60)")] int? timeout = null,
        [Description("Working directory (default: user profile)")] string? cwd = null,
        CancellationToken ct = default)
        => R.Text("shell", async c =>
        {
            if (string.IsNullOrWhiteSpace(command)) throw new ToolError(ErrorCodes.InvalidArgument, "command is empty");
            await R.ConfirmAsync("Run PowerShell:\n" + command, c);
            return await ShellRunner.RunAsync(command, timeout ?? R.Opt.ShellTimeoutSeconds, cwd, 30000, c);
        }, ct);

    [McpServerTool(Name = "file", Destructive = true, OpenWorld = false)]
    [Description("File system. action: read (text, with offset/limit lines), write (content, append), copy/move (to destination), delete (recursive for folders), list (pattern, recursive), search (pattern and/or contains text), info.")]
    public static Task<CallToolResult> File(
        [Description("read | write | copy | move | delete | list | search | info")] string action,
        [Description("File or folder path (environment variables and ~ allowed)")] string path,
        [Description("Text to write")] string? content = null,
        [Description("Target path for copy/move")] string? destination = null,
        [Description("Wildcard for list/search, e.g. *.pdf")] string? pattern = null,
        [Description("search: text the file must contain")] string? contains = null,
        bool recursive = false, bool overwrite = false, bool append = false,
        [Description("read: first line (1-based)")] int offset = 1,
        [Description("read: number of lines (0 = all)")] int limit = 0,
        [Description("list/search: maximum results (default 200)")] int max_results = 200,
        CancellationToken ct = default)
        => R.Text("file", async c =>
        {
            action = (action ?? "").Trim().ToLowerInvariant();
            switch (action)
            {
                case "read": return FileOps.Read(path, offset, limit, 40000);
                case "write":
                    if (content == null) throw new ToolError(ErrorCodes.InvalidArgument, "content is required");
                    if (!append && System.IO.File.Exists(FileOps.Full(path))) await R.ConfirmAsync($"Overwrite file {FileOps.Full(path)}", c);
                    return FileOps.Write(path, content, append);
                case "copy":
                    if (destination == null) throw new ToolError(ErrorCodes.InvalidArgument, "destination is required");
                    if (overwrite) await R.ConfirmAsync($"Copy {FileOps.Full(path)} over {FileOps.Full(destination)}", c);
                    return FileOps.Copy(path, destination, overwrite);
                case "move":
                case "rename":
                    if (destination == null) throw new ToolError(ErrorCodes.InvalidArgument, "destination is required");
                    await R.ConfirmAsync($"Move {FileOps.Full(path)} to {FileOps.Full(destination)}", c);
                    return FileOps.Move(path, destination, overwrite);
                case "delete":
                    await R.ConfirmAsync($"Delete {FileOps.Full(path)}{(recursive ? " (with all contents)" : "")}", c);
                    return FileOps.Delete(path, recursive);
                case "list": return FileOps.List(path, pattern, recursive, Math.Clamp(max_results, 1, 5000));
                case "search": return await Task.Run(() => FileOps.Search(path, pattern, contains, Math.Clamp(max_results, 1, 5000)), c);
                case "info": return FileOps.Info(path);
                default: throw new ToolError(ErrorCodes.InvalidArgument, "action must be read, write, copy, move, delete, list, search or info");
            }
        }, ct);

    [McpServerTool(Name = "registry", Destructive = true, OpenWorld = false)]
    [Description("Windows registry. action: get (value, or all values when name is omitted), set (name, data, type string|expand|dword|qword|multi|binary), delete (value by name, or the whole key), list (subkeys and values). Paths like HKCU\\Software\\Foo.")]
    public static Task<CallToolResult> Registry(
        [Description("get | set | delete | list")] string action,
        [Description("Key path, e.g. HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run")] string path,
        [Description("Value name (\"\" = default value)")] string? name = null,
        [Description("Data to set (dword/qword decimal or 0x hex, multi: lines, binary: hex)")] string? data = null,
        [Description("string | expand | dword | qword | multi | binary (default string)")] string? type = null,
        CancellationToken ct = default)
        => R.Text("registry", async c =>
        {
            action = (action ?? "").Trim().ToLowerInvariant();
            switch (action)
            {
                case "get": return RegistryOps.Get(path, name);
                case "list": return RegistryOps.List(path, 300);
                case "set":
                    if (name == null || data == null) throw new ToolError(ErrorCodes.InvalidArgument, "name and data are required");
                    await R.ConfirmAsync($"Set registry value {path}\\{name} = {data}", c);
                    return RegistryOps.Set(path, name, data, type);
                case "delete":
                    await R.ConfirmAsync(name != null ? $"Delete registry value {path}\\{name}" : $"Delete registry key {path} and all subkeys", c);
                    return RegistryOps.Delete(path, name);
                default: throw new ToolError(ErrorCodes.InvalidArgument, "action must be get, set, delete or list");
            }
        }, ct);

    [McpServerTool(Name = "process", Destructive = true, OpenWorld = false)]
    [Description("List running processes (filter by name/pid/window title; sort by memory, cpu, name or pid) or kill one by pid or name.")]
    public static Task<CallToolResult> Process(
        [Description("list | kill")] string action = "list",
        [Description("list: name, pid or window-title filter")] string? filter = null,
        [Description("kill: process id")] int? pid = null,
        [Description("kill: process name (all instances), e.g. notepad")] string? name = null,
        [Description("kill: also kill child processes")] bool tree = true,
        [Description("list: memory | cpu | name | pid")] string sort = "memory",
        [Description("list: maximum rows (default 60)")] int max = 60,
        CancellationToken ct = default)
        => R.Text("process", async c =>
        {
            action = (action ?? "list").Trim().ToLowerInvariant();
            if (action == "list") return ProcessOps.List(filter, sort, Math.Clamp(max, 1, 1000));
            if (action != "kill") throw new ToolError(ErrorCodes.InvalidArgument, "action must be list or kill");
            await R.ConfirmAsync($"Kill process {(pid?.ToString() ?? name)}", c);
            return ProcessOps.Kill(pid, name, tree);
        }, ct);

    [McpServerTool(Name = "clipboard", OpenWorld = false)]
    [Description("Get or set the clipboard text.")]
    public static Task<CallToolResult> Clipboard(
        [Description("get | set")] string action = "get",
        [Description("Text for set")] string? text = null,
        CancellationToken ct = default)
        => R.Text("clipboard", _ =>
        {
            action = (action ?? "get").Trim().ToLowerInvariant();
            if (action == "get") return ClipboardOps.GetAsync(20000);
            if (action == "set") return ClipboardOps.SetAsync(text ?? throw new ToolError(ErrorCodes.InvalidArgument, "text is required"));
            throw new ToolError(ErrorCodes.InvalidArgument, "action must be get or set");
        }, ct);

    [McpServerTool(Name = "notify", OpenWorld = false)]
    [Description("Show a Windows toast notification.")]
    public static Task<CallToolResult> Notify(
        [Description("Title line")] string title,
        [Description("Body text")] string message = "",
        bool silent = false,
        CancellationToken ct = default)
        => R.Text("notify", _ => MessageThread.Instance.Invoke(() => Toast.Show(title, message, silent)), ct);
}
