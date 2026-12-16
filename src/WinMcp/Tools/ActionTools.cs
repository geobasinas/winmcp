using System.ComponentModel;
using System.Text;
using System.Text.Json.Serialization;
using Interop.UIAutomationClient;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WinMcp.Automation;
using WinMcp.Input;
using WinMcp.Native;
using WinMcp.Safety;
using WinMcp.Util;

namespace WinMcp.Tools;

public sealed class FieldValue
{
    [JsonPropertyName("id"), Description("Element id")] public int Id { get; set; }
    [JsonPropertyName("text"), Description("Text to enter (replaces the current value unless clear=false)")] public string? Text { get; set; }
    [JsonPropertyName("checked"), Description("For checkboxes/switches/radios: desired state")] public bool? Checked { get; set; }
    [JsonPropertyName("option"), Description("For comboboxes/lists: name of the option to choose")] public string? Option { get; set; }
    [JsonPropertyName("clear"), Description("Replace existing text (default true)")] public bool? Clear { get; set; }
}

[McpServerToolType]
public static class ActionTools
{
    private static string Re(Target t) => t.Reresolved ? " (re-resolved: the UI had changed since the snapshot)" : "";

    [McpServerTool(Name = "click", OpenWorld = false)]
    [Description("Click an element by id, or screen coordinates. Plain left clicks on ids use UIA patterns (Invoke/Toggle/Select/Expand) that work without moving the mouse or focusing; " +
                 "other clicks use real mouse input. Returns the method used and what changed (opened dialogs/menus, window diff).")]
    public static Task<CallToolResult> Click(
        [Description("Element id from snapshot")] int? id = null,
        [Description("Screen x (physical pixels)")] int? x = null,
        [Description("Screen y (physical pixels)")] int? y = null,
        [Description("left | right | middle")] string button = "left",
        bool double_click = false,
        [Description("Modifiers held during the click, e.g. \"ctrl\" or \"ctrl+shift\"")] string? modifiers = null,
        [Description("Force real mouse input even when a UIA pattern exists")] bool mouse = false,
        CancellationToken ct = default)
        => R.OnUia("click", c =>
        {
            var btn = R.Button(button);
            var mods = R.Modifiers(modifiers);
            int count = double_click ? 2 : 1;
            if (id is int eid)
            {
                var t = ElementActions.Resolve(eid);
                var obs = Observer.Begin(t.Top);
                var path = ElementActions.Click(t, btn, count, mods, mouse);
                return R.Join($"clicked {t.Desc}{Re(t)} via {path}", obs.End());
            }
            var (px, py) = R.Point(x, y);
            var top = R.WindowAt(px, py);
            Integrity.EnsureCanControl(top);
            Highlighter.FlashPoint(px, py);
            var o = Observer.Begin(top);
            InputSender.Click(px, py, btn, count, mods);
            var under = top != IntPtr.Zero ? " in " + WindowFinder.Info(top).Short() : "";
            return R.Join($"mouse {(count == 2 ? "double-" : "")}{btn.ToString().ToLowerInvariant()} click at {px},{py}{under}", o.End());
        }, ct);

    [McpServerTool(Name = "type", OpenWorld = false)]
    [Description("Type Unicode text into an element (id) or, without id, into the focused control of the foreground window. Uses ValuePattern when possible (works in background windows); " +
                 "otherwise focuses the window and sends keystrokes, failing instead of typing into a different window.")]
    public static Task<CallToolResult> Type(
        [Description("Text to type")] string text,
        [Description("Element id (edit, document, combobox); omit to type into whatever has focus")] int? id = null,
        [Description("Replace the current content")] bool clear = false,
        [Description("Press Enter afterwards")] bool enter = false,
        [Description("Force keystrokes instead of ValuePattern (for fields that react to key events)")] bool keys = false,
        CancellationToken ct = default)
        => R.OnUia("type", c =>
        {
            text ??= "";
            if (id is int eid)
            {
                var t = ElementActions.Resolve(eid);
                var obs = Observer.Begin(t.Top);
                var how = ElementActions.Type(t, text, clear, enter, keys, c);
                var head = $"typed {text.Length} chars into {t.Desc}{Re(t)} via {how}";
                if (t.U?.CurrentIsPassword != 1 && !enter)
                {
                    var v = ElementActions.ReadValue(t);
                    if (v != null) head += $"; value now {Text.Quote(Text.Truncate(v.Replace("\r\n", "\n").Replace('\n', '⏎'), 120))}";
                }
                return R.Join(head, obs.End());
            }
            var top = Win32.RootOf(Win32.GetForegroundWindow());
            if (top == IntPtr.Zero) throw new ToolError(ErrorCodes.FocusFailed, "No foreground window to type into. Pass an element id.");
            Integrity.EnsureCanControl(top);
            var o = Observer.Begin(top);
            if (clear) { InputSender.SendChord(KeyParser.ParseChord("ctrl+a"), top); InputSender.Press(0x2E, true); }
            for (int i = 0; i < text.Length; i += 32)
            {
                c.ThrowIfCancellationRequested();
                Focus.EnsureForeground(top, "type");
                InputSender.TypeText(text.Substring(i, Math.Min(32, text.Length - i)), c);
            }
            if (enter) { Focus.EnsureForeground(top, "press Enter"); InputSender.Press(KeyParser.VK_RETURN); }
            return R.Join($"typed {text.Length} chars as keystrokes into {WindowFinder.Info(top).Short()}{(enter ? " + Enter" : "")}", o.End());
        }, ct, 120000);

    [McpServerTool(Name = "scroll", OpenWorld = false)]
    [Description("Scroll a container (by element id, or the thing under screen x,y), vertically or horizontally, or scroll an element into view. Uses ScrollPattern when available, else the mouse wheel.")]
    public static Task<CallToolResult> Scroll(
        [Description("Element id (the scrollable list/page, or any element inside it)")] int? id = null,
        int? x = null, int? y = null,
        [Description("up | down | left | right")] string direction = "down",
        [Description("Lines (or pages with page=true; wheel notches for coordinates)")] int amount = 3,
        [Description("Scroll by pages instead of lines")] bool page = false,
        [Description("Scroll so that element id becomes visible")] bool into_view = false,
        CancellationToken ct = default)
        => R.OnUia("scroll", c =>
        {
            direction = (direction ?? "down").Trim().ToLowerInvariant();
            if (direction is not ("up" or "down" or "left" or "right")) throw new ToolError(ErrorCodes.InvalidArgument, "direction must be up, down, left or right");
            amount = Math.Clamp(amount, 1, 100);
            if (id is int eid)
            {
                var t = ElementActions.Resolve(eid);
                var obs = Observer.Begin(t.Top);
                var how = into_view ? ElementActions.ScrollIntoView(t) : ElementActions.Scroll(t, direction, amount, page);
                return R.Join($"{(into_view ? "scrolled into view" : "scrolled")} {t.Desc}{Re(t)}: {how}", obs.End(150));
            }
            if (into_view) throw new ToolError(ErrorCodes.InvalidArgument, "into_view needs an element id.");
            var (px, py) = R.Point(x, y);
            var top = R.WindowAt(px, py);
            Integrity.EnsureCanControl(top);
            var o = Observer.Begin(top);
            bool horizontal = direction is "left" or "right";
            bool forward = direction is "down" or "right";
            InputSender.Wheel(px, py, (forward ? -1 : 1) * amount * (page ? 5 : 1), horizontal);
            return R.Join($"mouse wheel {direction} {amount}{(page ? " pages" : "")} at {px},{py}", o.End(150));
        }, ct);

    [McpServerTool(Name = "move", OpenWorld = false)]
    [Description("Hover the mouse over an element or point, or drag and drop from one element/point to another (set a to_id or to_x/to_y).")]
    public static Task<CallToolResult> Move(
        [Description("Element to hover or drag from")] int? id = null,
        int? x = null, int? y = null,
        [Description("Drop target element")] int? to_id = null,
        int? to_x = null, int? to_y = null,
        [Description("Mouse button for dragging: left | right")] string button = "left",
        [Description("Modifiers held while dragging, e.g. \"ctrl\" to copy")] string? modifiers = null,
        CancellationToken ct = default)
        => R.OnUia("move", c =>
        {
            int sx, sy; IntPtr top; string from;
            if (id is int eid)
            {
                var t = ElementActions.Resolve(eid);
                (sx, sy) = ElementActions.PointOf(t);
                top = t.Top; from = t.Desc;
            }
            else
            {
                (sx, sy) = R.Point(x, y);
                top = R.WindowAt(sx, sy); from = $"{sx},{sy}";
            }
            Integrity.EnsureCanControl(top);
            var note = ElementActions.EnsurePointReachable(top, sx, sy);
            bool drag = to_id != null || to_x != null || to_y != null;
            var obs = Observer.Begin(top);
            if (!drag)
            {
                Highlighter.FlashPoint(sx, sy);
                InputSender.MoveTo(sx, sy);
                return R.Join($"hovering {from} at {sx},{sy}{(note != null ? "; " + note : "")}", obs.End(400));
            }
            int tx, ty; string to;
            if (to_id is int tid)
            {
                var tt = ElementActions.Resolve(tid);
                (tx, ty) = ElementActions.PointOf(tt);
                to = tt.Desc;
                Integrity.EnsureCanControl(tt.Top);
                var cover = R.WindowAt(tx, ty);
                if (cover != tt.Top)
                    throw new ToolError(ErrorCodes.Failed, $"The drop target {to} at {tx},{ty} is covered by {Text.Quote(Win32.GetWindowTitle(cover))}; nothing was dragged. Arrange the windows so both ends are visible.");
            }
            else { (tx, ty) = R.Point(to_x, to_y, "to_x and to_y"); to = $"{tx},{ty}"; Integrity.EnsureCanControl(R.WindowAt(tx, ty)); }
            Highlighter.FlashPoint(sx, sy);
            InputSender.Drag(sx, sy, tx, ty, R.Button(button), 500, R.Modifiers(modifiers));
            Highlighter.FlashPoint(tx, ty);
            return R.Join($"dragged {from} ({sx},{sy}) → {to} ({tx},{ty}){(note != null ? "; " + note : "")}", obs.End(250));
        }, ct);

    [McpServerTool(Name = "shortcut", OpenWorld = false)]
    [Description("Press keys: a chord like \"ctrl+s\", \"alt+f4\", \"win+d\", \"win\" or a space-separated sequence like \"ctrl+k ctrl+s\" or \"down down enter\". " +
                 "Sent to the foreground window, or to the given window after bringing it forward (verified).")]
    public static Task<CallToolResult> Shortcut(
        [Description("Keys: modifiers ctrl/shift/alt/win joined with +; names like enter, tab, esc, f5, up, pagedown, home, del, space, a, 1, vk0x41")] string keys,
        [Description(R.WinDesc)] string? window = null,
        [Description("Repeat the whole sequence this many times")] int repeat = 1,
        CancellationToken ct = default)
        => R.OnUia("shortcut", c =>
        {
            var seq = KeyParser.ParseSequence(keys);
            if (seq.Count == 0) throw new ToolError(ErrorCodes.InvalidArgument, "keys is empty");
            IntPtr top;
            string? how = null;
            if (!string.IsNullOrWhiteSpace(window))
            {
                var w = WindowFinder.Resolve(window);
                Integrity.EnsureCanControl(w.Hwnd);
                how = Focus.BringToFront(w.Hwnd);
                top = w.Hwnd;
            }
            else top = Win32.RootOf(Win32.GetForegroundWindow());
            if (top != IntPtr.Zero) Integrity.EnsureCanControl(top);
            bool global = seq.All(ch => ch.Modifiers.Any(m => m.Vk is KeyParser.VK_LWIN or KeyParser.VK_RWIN) || ch.Key.Vk is KeyParser.VK_LWIN or KeyParser.VK_RWIN);
            var obs = Observer.Begin(top);
            repeat = Math.Clamp(repeat, 1, 200);
            for (int r = 0; r < repeat; r++)
                foreach (var chord in seq)
                {
                    c.ThrowIfCancellationRequested();
                    EmergencyStop.ThrowIfStopped();
                    if (window != null && !global) Focus.EnsureForeground(top, "send " + chord);
                    InputSender.SendChord(chord, top);
                    if (seq.Count > 1 || repeat > 1) Thread.Sleep(25);
                }
            var target = top != IntPtr.Zero ? " to " + WindowFinder.Info(top).Short() : "";
            return R.Join($"pressed {string.Join(" ", seq)}{(repeat > 1 ? $" ×{repeat}" : "")}{target}{(how != null ? $" ({how})" : "")}", obs.End(250));
        }, ct, 60000);

    [McpServerTool(Name = "select", OpenWorld = false)]
    [Description("Select several items (list/tree/grid items, files) in one call, or choose an option by name in a combobox/list/menu (id + option).")]
    public static Task<CallToolResult> Select(
        [Description("Item ids to select")] int[]? ids = null,
        [Description("replace (default: first replaces the selection, rest are added) | add | remove")] string mode = "replace",
        [Description("Combobox/list id whose option should be chosen (with option)")] int? id = null,
        [Description("Option name to choose inside id")] string? option = null,
        CancellationToken ct = default)
        => R.OnUia("select", c =>
        {
            if (id is int cid)
            {
                if (string.IsNullOrEmpty(option)) throw new ToolError(ErrorCodes.InvalidArgument, "option is required with id");
                var t = ElementActions.Resolve(cid);
                var o = Observer.Begin(t.Top);
                return R.Join($"{t.Desc}{Re(t)}: {ElementOptions.Choose(t, option)}", o.End());
            }
            if (ids == null || ids.Length == 0) throw new ToolError(ErrorCodes.InvalidArgument, "Give ids (items to select) or id + option.");
            var sb = new StringBuilder();
            Observer? obs = null;
            int ok = 0;
            for (int i = 0; i < ids.Length; i++)
            {
                c.ThrowIfCancellationRequested();
                try
                {
                    var t = ElementActions.Resolve(ids[i]);
                    obs ??= Observer.Begin(t.Top);
                    string how;
                    if (mode == "remove")
                    {
                        var s = ElementActions.Pattern<IUIAutomationSelectionItemPattern>(t.U, PatternIds.SelectionItem)
                                ?? throw new ToolError(ErrorCodes.NotSupported, $"{t.Desc} is not selectable");
                        s.RemoveFromSelection(); how = "RemoveFromSelection";
                    }
                    else how = ElementActions.Select(t, add: mode == "add" || i > 0);
                    var sel = ElementActions.IsSelected(t);
                    sb.Append($"{t.Desc}{Re(t)}: {how}{(sel == null ? "" : sel.Value ? " → selected" : " → not selected")}\n");
                    ok++;
                }
                catch (ToolError e) { sb.Append($"[{ids[i]}] {e}\n"); if (e.Code == ErrorCodes.Paused) break; }
            }
            var head = $"{ok}/{ids.Length} items {(mode == "remove" ? "deselected" : "selected")}\n" + sb.ToString().TrimEnd();
            return R.Join(head, obs?.End());
        }, ct, 60000);

    [McpServerTool(Name = "fill", OpenWorld = false)]
    [Description("Fill several form fields in one call: text boxes (text), checkboxes/switches (checked), comboboxes/lists (option). Optionally click a submit button afterwards. " +
                 "Each field is reported separately; one failing field does not stop the others.")]
    public static Task<CallToolResult> Fill(
        [Description("Fields to set, e.g. [{\"id\":5,\"text\":\"Γιώργος\"},{\"id\":7,\"checked\":true},{\"id\":9,\"option\":\"Greece\"}]")] FieldValue[] fields,
        [Description("Button id to click when all fields succeeded")] int? submit = null,
        CancellationToken ct = default)
        => R.OnUia("fill", c =>
        {
            if (fields == null || fields.Length == 0) throw new ToolError(ErrorCodes.InvalidArgument, "fields is empty");
            var sb = new StringBuilder();
            Observer? obs = null;
            int ok = 0;
            foreach (var f in fields)
            {
                c.ThrowIfCancellationRequested();
                try
                {
                    var t = ElementActions.Resolve(f.Id);
                    obs ??= Observer.Begin(t.Top);
                    var parts = new List<string>();
                    if (f.Option != null) parts.Add(ElementOptions.Choose(t, f.Option));
                    if (f.Checked is bool want) parts.Add(ElementOptions.SetChecked(t, want));
                    if (f.Text != null)
                    {
                        var how = ElementActions.Type(t, f.Text, f.Clear ?? true, false, false, c);
                        var v = t.U?.CurrentIsPassword == 1 ? null : ElementActions.ReadValue(t);
                        parts.Add($"text via {how}{(v != null ? $" → {Text.Quote(Text.Truncate(v, 60))}" : "")}");
                    }
                    if (parts.Count == 0) throw new ToolError(ErrorCodes.InvalidArgument, "nothing to set (give text, checked or option)");
                    sb.Append($"{t.Desc}{Re(t)}: {string.Join("; ", parts)}\n");
                    ok++;
                }
                catch (ToolError e) { sb.Append($"[{f.Id}] {e}\n"); if (e.Code == ErrorCodes.Paused) break; }
            }
            if (submit is int sid)
            {
                if (ok == fields.Length)
                {
                    var t = ElementActions.Resolve(sid);
                    obs ??= Observer.Begin(t.Top);
                    sb.Append($"submit {t.Desc}: {ElementActions.Click(t, MouseButton.Left, 1, null, false)}\n");
                }
                else sb.Append("submit skipped because some fields failed\n");
            }
            return R.Join($"{ok}/{fields.Length} fields set\n" + sb.ToString().TrimEnd(), obs?.End(300));
        }, ct, 120000);

    [McpServerTool(Name = "wait", ReadOnly = true, OpenWorld = false)]
    [Description("Wait for a fixed time, or until a UI condition holds (event-driven via UIA events, no polling): " +
                 "until=appear|disappear (element by name/role/automation_id in window), change (element id's value/name/state changes, or equals value), " +
                 "window_open|window_close (window title contains name), stable (the window stops changing).")]
    public static Task<CallToolResult> Wait(
        [Description("Plain wait in seconds (when until is omitted)")] double? seconds = null,
        [Description("appear | disappear | change | window_open | window_close | stable")] string? until = null,
        [Description("Element name (substring, case-insensitive) or window title for window_open/close")] string? name = null,
        [Description("Element role, e.g. button, edit, dialog, text")] string? role = null,
        [Description("Element AutomationId")] string? automation_id = null,
        [Description("Element id for until=change")] int? id = null,
        [Description("For change: wait until the value/name equals this (otherwise any change)")] string? value = null,
        [Description(R.WinDesc)] string? window = null,
        [Description("Give up after this many seconds (default 10)")] double timeout = 10,
        [Description("For stable: how long the UI must stay quiet, ms (default 500)")] int quiet_ms = 500,
        CancellationToken ct = default)
        => R.Text("wait", async c =>
        {
            int tmo = (int)(Math.Clamp(timeout, 0.1, 300) * 1000);
            if (string.IsNullOrWhiteSpace(until))
            {
                var s = Math.Clamp(seconds ?? 1, 0, 300);
                await Task.Delay(TimeSpan.FromSeconds(s), c);
                return $"waited {s:0.##} s";
            }
            until = until.Trim().ToLowerInvariant();
            switch (until)
            {
                case "stable":
                {
                    var w = WindowFinder.Resolve(window);
                    var (ok, ms, events) = await Waiter.StableAsync(w.Hwnd, Math.Clamp(quiet_ms, 50, 10000), tmo, c);
                    return ok ? $"{w.Short()} stable after {ms:0} ms ({events} UI events seen)" : throw new ToolError(ErrorCodes.Timeout, $"{w.Short()} kept changing for {ms / 1000:0.#} s ({events} events).");
                }
                case "window_open":
                {
                    if (string.IsNullOrEmpty(name)) throw new ToolError(ErrorCodes.InvalidArgument, "name (window title substring) is required");
                    WinInfo? found = null;
                    var (ok, msg, ms) = await Waiter.UntilAsync(IntPtr.Zero, true, () =>
                    {
                        found = WindowFinder.Best(WindowFinder.List(), name);
                        return found != null ? "window open: " + found.Short() : null;
                    }, tmo, c);
                    return ok ? $"{msg} after {ms:0} ms" : throw new ToolError(ErrorCodes.Timeout, $"No window matching {Text.Quote(name)} opened within {timeout:0.#} s.");
                }
                case "window_close":
                {
                    WinInfo? w;
                    try { w = string.IsNullOrEmpty(name) ? WindowFinder.Resolve(window) : WindowFinder.Best(WindowFinder.List(), name); }
                    catch (ToolError e) when (e.Code is ErrorCodes.WindowClosed or ErrorCodes.WindowNotFound && !string.IsNullOrEmpty(window)) { w = null; }
                    if (w == null) return $"closed: no open window matches {Text.Quote(name ?? window ?? "")}";
                    var (ok, msg, ms) = await Waiter.UntilAsync(IntPtr.Zero, true, () => !Win32.IsWindow(w.Hwnd) || !Win32.IsWindowVisible(w.Hwnd) ? "closed " + w.Short() : null, tmo, c);
                    return ok ? $"{msg} after {ms:0} ms" : throw new ToolError(ErrorCodes.Timeout, $"{w.Short()} is still open after {timeout:0.#} s.");
                }
                case "appear":
                case "disappear":
                {
                    if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(role) && string.IsNullOrEmpty(automation_id))
                        throw new ToolError(ErrorCodes.InvalidArgument, "Give name, role and/or automation_id to identify the element.");
                    var w = WindowFinder.Resolve(window);
                    bool appear = until == "appear";
                    bool chromium = WebContent.EngineOf(w.Hwnd) == WebEngine.Chromium;
                    if (chromium) await UiaThread.Instance.Run(() => Snapshotter.Instance.FetchWindow(w.Hwnd, maxRaw: 3000), 15000, c);
                    var sinceActivation = System.Diagnostics.Stopwatch.StartNew();
                    string desc = string.Join(" ", new[] { role, name != null ? Text.Quote(name) : null, automation_id != null ? "#" + automation_id : null }.Where(s => s != null));
                    var (ok, msg, ms) = await Waiter.UntilAsync(w.Hwnd, false, () =>
                    {
                        var e = Waiter.Find(w.Hwnd, name, role, automation_id);
                        if (e == null && appear && chromium && sinceActivation.ElapsedMilliseconds > 1000)
                        {
                            // A page that was still loading may have missed the accessibility request.
                            WebContent.EnsureChromiumAccessibility(w.Hwnd, force: true);
                            sinceActivation.Restart();
                        }
                        if (appear && e != null)
                        {
                            try
                            {
                                var raw = UiaTreeBuilder.FromCached(e.BuildUpdatedCache(Uia.ProbeRequest));
                                raw.Native = e;
                                var rec = Snapshotter.Instance.Registry.Register(raw, w.Hwnd);
                                return $"appeared: {rec.Describe()} @{raw.Bounds}";
                            }
                            catch { return "appeared: " + desc; }
                        }
                        return !appear && e == null ? "gone: " + desc : null;
                    }, tmo, c);
                    return ok ? $"{msg} after {ms:0} ms" : throw new ToolError(ErrorCodes.Timeout, $"{desc} did not {(appear ? "appear" : "disappear")} in {w.Short()} within {timeout:0.#} s.");
                }
                case "change":
                {
                    if (id is not int eid) throw new ToolError(ErrorCodes.InvalidArgument, "id is required for until=change");
                    var (top, initial) = await UiaThread.Instance.Run(() => { var t = ElementActions.Resolve(eid); return (t.Top, State(t)); }, 10000, c);
                    var (ok, msg, ms) = await Waiter.UntilAsync(top, false, () =>
                    {
                        Target t;
                        try { t = ElementActions.Resolve(eid); }
                        catch (ToolError e) when (e.Code is ErrorCodes.StaleElement or ErrorCodes.WindowClosed) { return value == null ? $"element [{eid}] disappeared" : null; }
                        var now = State(t);
                        if (value != null)
                            return now.Value == value || now.Name == value || Text.Fold(now.Value).Contains(Text.Fold(value)) ? $"{t.Desc} now ={Text.Quote(now.Value)}" : null;
                        return now != initial ? $"{t.Desc} changed: {Diff(initial, now)}" : null;
                    }, tmo, c);
                    return ok ? $"{msg} after {ms:0} ms" : throw new ToolError(ErrorCodes.Timeout, $"[{eid}] did not {(value != null ? "reach " + Text.Quote(value) : "change")} within {timeout:0.#} s.");
                }
                default:
                    throw new ToolError(ErrorCodes.InvalidArgument, "until must be appear, disappear, change, window_open, window_close or stable");
            }
        }, ct);

    private sealed record ElState(string Name, string Value, string Flags);

    private static ElState State(Target t)
    {
        string flags = "";
        try
        {
            if (t.U is { } e)
            {
                flags += e.CurrentIsEnabled != 0 ? "enabled" : "disabled";
                if (ElementActions.Pattern<IUIAutomationTogglePattern>(e, PatternIds.Toggle) is { } tg) flags += " toggle=" + tg.CurrentToggleState;
                if (ElementActions.Pattern<IUIAutomationExpandCollapsePattern>(e, PatternIds.ExpandCollapse) is { } ec) flags += " " + ec.CurrentExpandCollapseState;
                if (ElementActions.Pattern<IUIAutomationSelectionItemPattern>(e, PatternIds.SelectionItem) is { } si) flags += si.CurrentIsSelected != 0 ? " selected" : "";
                return new ElState(e.CurrentName ?? "", ElementActions.ReadValue(t) ?? "", flags);
            }
        }
        catch { }
        return new ElState(t.Rec.Name, ElementActions.ReadValue(t) ?? "", flags);
    }

    private static string Diff(ElState a, ElState b)
    {
        var parts = new List<string>();
        if (a.Name != b.Name) parts.Add($"name {Text.Quote(Text.Truncate(a.Name, 60))} → {Text.Quote(Text.Truncate(b.Name, 60))}");
        if (a.Value != b.Value) parts.Add($"value {Text.Quote(Text.Truncate(a.Value, 60))} → {Text.Quote(Text.Truncate(b.Value, 60))}");
        if (a.Flags != b.Flags) parts.Add($"state {a.Flags} → {b.Flags}");
        return string.Join("; ", parts);
    }
}
