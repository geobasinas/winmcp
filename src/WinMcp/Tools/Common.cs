using System.Diagnostics;
using System.Runtime.InteropServices;
using ModelContextProtocol.Protocol;
using WinMcp.Automation;
using WinMcp.Config;
using WinMcp.Native;
using WinMcp.Safety;
using WinMcp.Util;

namespace WinMcp.Tools;

/// <summary>Shared plumbing: error mapping, emergency-stop cancellation, logging, UIA-thread dispatch.</summary>
public static class R
{
    public static Options Opt { get; set; } = new();

    /// <summary>Tools that drive the one mouse/keyboard/foreground; with several agents connected they take turns.</summary>
    private static readonly HashSet<string> Acting = new(StringComparer.OrdinalIgnoreCase) { "click", "type", "scroll", "move", "shortcut", "select", "fill", "app", "ocr" };
    private static readonly SemaphoreSlim Turn = new(1, 1);

    public const string WinDesc = "Target window: title or process-name substring, handle \"0x1A2B\", \"pid:1234\"; omit for the foreground window";

    public static CallToolResult Ok(string s) => new() { Content = [new TextContentBlock { Text = s }] };
    public static CallToolResult Err(string s) => new() { IsError = true, Content = [new TextContentBlock { Text = s }] };

    public static async Task<CallToolResult> Do(string tool, Func<CancellationToken, Task<CallToolResult>> fn, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            EmergencyStop.ThrowIfStopped();
            Confirm.ThrowIfPending();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, EmergencyStop.Token);
            bool turn = Acting.Contains(tool);
            if (turn) await Turn.WaitAsync(linked.Token).ConfigureAwait(false);
            CallToolResult r;
            try { r = await fn(linked.Token).ConfigureAwait(false); }
            finally { if (turn) Turn.Release(); }
            Log.Info($"{tool} ok {sw.ElapsedMilliseconds}ms");
            return r;
        }
        catch (ToolError e) { Log.Info($"{tool} {e.Code} {sw.ElapsedMilliseconds}ms: {e.Message}"); return Err(e.ToString()); }
        catch (OperationCanceledException) when (EmergencyStop.IsStopped)
        {
            try { EmergencyStop.ThrowIfStopped(); } catch (ToolError e) { return Err(e.ToString()); }
            return Err("ERROR AUTOMATION_STOPPED: stopped by the user.");
        }
        catch (OperationCanceledException) { return Err("ERROR CANCELLED: the request was cancelled."); }
        catch (UnauthorizedAccessException e) { Log.Info($"{tool} denied: {e.Message}"); return Err($"ERROR ACCESS_DENIED: {e.Message}"); }
        catch (Exception e) when (e is IOException or ArgumentException or FormatException or System.Security.SecurityException)
        {
            Log.Info($"{tool} failed: {e.Message}");
            return Err($"ERROR {ErrorCodes.Failed}: {e.Message}");
        }
        catch (COMException e) when (Uia.IsElementGone(e))
        {
            return Err($"ERROR {ErrorCodes.StaleElement}: the element is no longer available (the UI changed). Take a new snapshot.");
        }
        catch (Exception e)
        {
            Log.Error($"{tool} crashed", e);
            return Err($"ERROR {ErrorCodes.Failed}: {e.GetType().Name}: {e.Message}");
        }
    }

    public static Task<CallToolResult> Text(string tool, Func<CancellationToken, Task<string>> fn, CancellationToken ct) =>
        Do(tool, async c => Ok(await fn(c).ConfigureAwait(false)), ct);

    public static Task<CallToolResult> OnUia(string tool, Func<CancellationToken, string> fn, CancellationToken ct, int timeoutMs = 30000) =>
        Text(tool, c => UiaThread.Instance.Run(() => fn(c), timeoutMs, c), ct);

    public static string Join(string head, string? more) => string.IsNullOrEmpty(more) ? head : head + "\n" + more;

    public static Input.MouseButton Button(string? b) => (b ?? "left").Trim().ToLowerInvariant() switch
    {
        "left" or "" => Input.MouseButton.Left,
        "right" => Input.MouseButton.Right,
        "middle" => Input.MouseButton.Middle,
        _ => throw new ToolError(ErrorCodes.InvalidArgument, "button must be left, right or middle"),
    };

    public static List<Input.KeyStroke>? Modifiers(string? mods)
    {
        if (string.IsNullOrWhiteSpace(mods)) return null;
        var list = new List<Input.KeyStroke>();
        foreach (var part in mods.Split(new[] { '+', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var k = Input.KeyParser.ParseChord(part).Key;
            if (!Input.KeyParser.IsModifier(k.Vk)) throw new ToolError(ErrorCodes.InvalidArgument, $"'{part}' is not a modifier key (use ctrl, shift, alt, win).");
            list.Add(k);
        }
        return list;
    }

    public static void CheckPoint(int x, int y)
    {
        var vs = Displays.VirtualScreen();
        if (!vs.Contains(x, y)) throw new ToolError(ErrorCodes.InvalidArgument, $"Point {x},{y} is outside the screen ({vs}).");
    }

    public static IntPtr WindowAt(int x, int y) => Win32.RootOf(Win32.WindowFromPoint(new POINT(x, y)));

    public static (int X, int Y) Point(int? x, int? y, string what = "x and y")
    {
        if (x is not int px || y is not int py) throw new ToolError(ErrorCodes.InvalidArgument, $"Give an element id or both {what}.");
        CheckPoint(px, py);
        return (px, py);
    }

    public static async Task ConfirmAsync(string action, CancellationToken ct) => await Confirm.EnsureAsync(action, ct).ConfigureAwait(false);
}
