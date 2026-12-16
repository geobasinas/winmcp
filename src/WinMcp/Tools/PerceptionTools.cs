using System.ComponentModel;
using System.Drawing;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WinMcp.Automation;
using WinMcp.Capture;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Tools;

[McpServerToolType]
public static class PerceptionTools
{
    [McpServerTool(Name = "snapshot", ReadOnly = true, OpenWorld = false)]
    [Description("Accessibility tree of a window (or the whole desktop) as compact text. Each line: [id] role \"name\" =\"value\" @x,y,w,h {actions} states. " +
                 "Use the [id] with click/type/fill/select/scroll/move. Boxes are physical screen pixels (same space as screenshots and clicks). " +
                 "Includes web page content of Chrome/Edge/Firefox/Electron/WebView2. Ids stay valid until the element disappears.")]
    public static Task<CallToolResult> Snapshot(
        [Description(R.WinDesc)] string? window = null,
        [Description("window (default) | desktop (all visible windows + taskbar) | web (only the page content, no browser toolbar/tabs)")] string scope = "window",
        [Description("Only expand the subtree of this element id (e.g. a truncated list)")] int? root = null,
        [Description("Maximum elements to return (default 250)")] int? max_nodes = null,
        [Description("Also include elements scrolled out of view")] bool include_offscreen = false,
        CancellationToken ct = default)
        => R.OnUia("snapshot", _ => Snapshotter.Instance.Take(new SnapshotRequest
        {
            Window = window, Scope = scope?.Trim().ToLowerInvariant() ?? "window", Root = root,
            MaxNodes = max_nodes ?? Snapshotter.Instance.DefaultMaxNodes, IncludeOffscreen = include_offscreen,
        }).Text, ct, 45000);

    [McpServerTool(Name = "scrape", ReadOnly = true, OpenWorld = false)]
    [Description("Readable text of the current web page or document in a window, as Markdown (headings, lists, tables, links). Cheaper than a snapshot for reading.")]
    public static Task<CallToolResult> Scrape(
        [Description(R.WinDesc)] string? window = null,
        [Description("Maximum characters (default 20000)")] int max_chars = 20000,
        CancellationToken ct = default)
        => R.OnUia("scrape", _ =>
        {
            var w = WindowFinder.Resolve(window);
            var raw = Snapshotter.Instance.FetchWindow(w.Hwnd, null, 40000);
            var doc = WebContent.MainDocument(raw) ?? FindDocument(raw) ?? raw;
            var md = MarkdownBuilder.Build(doc, Math.Max(500, max_chars));
            var src = doc.Value is { Length: > 0 } v && v.Contains("://") ? " " + v : "";
            return $"# {Text.Truncate(w.Title, 120)}{(src.Length > 0 ? "\n<" + src.Trim() + ">" : "")}\n\n{md}";
        }, ct, 45000);

    private static RawNode? FindDocument(RawNode n)
    {
        if (n.ControlType == ControlTypes.Document) return n;
        foreach (var c in n.Children) { var d = FindDocument(c); if (d != null) return d; }
        return null;
    }

    [McpServerTool(Name = "displays", ReadOnly = true, OpenWorld = false)]
    [Description("Monitors (resolution, position, scaling, refresh), virtual desktops, and which window is on which monitor and desktop.")]
    public static Task<CallToolResult> DisplaysTool(CancellationToken ct = default)
        => R.Text("displays", _ =>
        {
            var sb = new StringBuilder();
            var mons = Displays.List();
            foreach (var m in mons)
                sb.Append($"monitor {m.Index}{(m.Primary ? " primary" : "")} {Text.Quote(m.Name)} {m.Bounds.W}x{m.Bounds.H} @{m.Bounds.X},{m.Bounds.Y} scale {m.ScalePercent}% ({m.Dpi} dpi) {m.RefreshHz} Hz, work area {m.WorkArea}\n");
            sb.Append($"virtual screen {Displays.VirtualScreen()} (physical pixels; all tools use this space)\n");
            List<DesktopInfo> desks = new();
            try { desks = VirtualDesktops.List(); } catch (Exception e) { Log.Debug("desktops: " + e.Message); }
            if (desks.Count > 0)
                sb.Append("virtual desktops: ").Append(string.Join(", ", desks.Select(d => $"{d.Index} {Text.Quote(d.Name)}{(d.Current ? " (current)" : "")}"))).Append('\n');
            sb.Append("windows (front to back):\n");
            foreach (var w in WindowFinder.List(includeCloaked: true))
            {
                var m = Displays.ForWindow(w.Hwnd, mons);
                string desk = "";
                if (desks.Count > 1)
                {
                    var id = VirtualDesktops.DesktopOf(w.Hwnd);
                    var d = id == null ? null : desks.FirstOrDefault(x => x.Id == id);
                    desk = d != null ? $" desktop {d.Index}" : "";
                }
                sb.Append(' ').Append(w.Short()).Append(" @").Append(w.Bounds).Append(m != null ? $" monitor {m.Index}" : "").Append(desk)
                  .Append(w.Foreground ? " foreground" : "").Append(w.Minimized ? " minimized" : "").Append(w.Maximized ? " maximized" : "")
                  .Append(Integrity.IsBlocked(w.Hwnd) ? " ADMIN" : "").Append('\n');
            }
            return Task.FromResult(sb.ToString().TrimEnd());
        }, ct);

    internal sealed record Shot(Bitmap Bmp, Box Area, string What, string Method, IntPtr Hwnd);

    internal static Shot Capture(string? window, int? monitor, string? region)
    {
        if (!string.IsNullOrWhiteSpace(region))
        {
            var p = region.Split(new[] { ',', ' ', 'x' }, StringSplitOptions.RemoveEmptyEntries).Select(s => int.Parse(s.Trim())).ToArray();
            if (p.Length != 4 || p[2] <= 0 || p[3] <= 0) throw new ToolError(ErrorCodes.InvalidArgument, "region must be \"x,y,width,height\" in screen pixels");
            var a = new Box(p[0], p[1], p[2], p[3]).Intersect(Displays.VirtualScreen());
            return new Shot(ScreenCapture.CaptureArea(a), a, $"region {a}", ScreenCapture.LastMethod, R.WindowAt(a.CenterX, a.CenterY));
        }
        if (monitor is int mi || string.Equals(window, "desktop", StringComparison.OrdinalIgnoreCase) || string.Equals(window, "screen", StringComparison.OrdinalIgnoreCase))
        {
            Box a; string what;
            if (monitor is int idx)
            {
                var m = Displays.List().FirstOrDefault(x => x.Index == idx) ?? throw new ToolError(ErrorCodes.NotFound, $"No monitor {idx}; see displays().");
                a = m.Bounds; what = $"monitor {idx}";
            }
            else { a = Displays.VirtualScreen(); what = "all monitors"; }
            return new Shot(ScreenCapture.CaptureArea(a), a, what, ScreenCapture.LastMethod, IntPtr.Zero);
        }
        var w = WindowFinder.Resolve(window);
        var bmp = ScreenCapture.CaptureWindow(w.Hwnd, out var area, out var method);
        return new Shot(bmp, area, "window " + w.Short(), method, w.Hwnd);
    }

    [McpServerTool(Name = "screenshot", ReadOnly = true, OpenWorld = false)]
    [Description("Image of a window (default: foreground), a monitor, the whole desktop, or a region. Use for content the snapshot cannot describe (canvas, games, images). " +
                 "marks=true draws numbered boxes on interactive elements; the numbers are element ids usable with click/type.")]
    public static Task<CallToolResult> Screenshot(
        [Description(R.WinDesc + "; \"desktop\" for all monitors")] string? window = null,
        [Description("Monitor index from displays()")] int? monitor = null,
        [Description("Screen region \"x,y,width,height\" (physical pixels)")] string? region = null,
        [Description("Draw element-id marks over interactive elements")] bool marks = false,
        [Description("Longest side of the returned image in pixels (default 1280)")] int? max_size = null,
        [Description("jpeg (default, small) or png (exact)")] string format = "jpeg",
        CancellationToken ct = default)
        => R.Do("screenshot", async c =>
        {
            var shot = await Task.Run(() => Capture(window, monitor, region), c);
            using var bmp = shot.Bmp;
            var img = ImageTools.Fit(bmp, max_size ?? R.Opt.ScreenshotMaxSize, out double scale);
            try
            {
                var legend = new StringBuilder();
                if (marks)
                {
                    var targetWin = shot.Hwnd != IntPtr.Zero ? Win32.Hex(shot.Hwnd) : null;
                    var list = await UiaThread.Instance.Run(() =>
                    {
                        var snap = Snapshotter.Instance.Take(new SnapshotRequest { Window = targetWin, MaxNodes = 400, Header = false });
                        return snap.Compact!.All().Where(n => n.Id > 0 && TreeCompactor.IsActionable(n.Src) && !n.Src.Bounds.IsEmpty && n.Src.Bounds.Intersects(shot.Area))
                            .Select(n => (n.Id, n.Src.Bounds, TreeFormatter.Signature(n))).ToList();
                    }, 30000, c);
                    ImageTools.DrawMarks(img, list.Select(l => (l.Id, l.Bounds)), shot.Area, scale);
                    foreach (var l in list.Take(150)) legend.Append(l.Item3).Append('\n');
                }
                var bytes = ImageTools.Encode(img, format, 78, out var mime);
                var info = $"{shot.What} | area @{shot.Area} | image {img.Width}x{img.Height}" +
                           (scale != 1 ? $" (scale {scale:0.###}: screen = {shot.Area.X} + image_x / {scale:0.###}, {shot.Area.Y} + image_y / {scale:0.###})" : " (1:1, screen = area origin + image coords)") +
                           $" | {shot.Method} | {bytes.Length / 1024} KB";
                if (legend.Length > 0) info += "\nmarks:\n" + legend.ToString().TrimEnd();
                return new CallToolResult { Content = [ImageContentBlock.FromBytes(bytes, mime), new TextContentBlock { Text = info }] };
            }
            finally { if (!ReferenceEquals(img, bmp)) img.Dispose(); }
        }, ct);

    [McpServerTool(Name = "ocr", OpenWorld = false)]
    [Description("Read text on screen with Windows OCR (installed languages, e.g. Greek), returning each line with its box. With click=\"text\" it clicks the center of that text instead.")]
    public static Task<CallToolResult> Ocr(
        [Description(R.WinDesc + "; \"desktop\" for all monitors")] string? window = null,
        [Description("Monitor index")] int? monitor = null,
        [Description("Screen region \"x,y,width,height\"")] string? region = null,
        [Description("OCR language tag(s) such as \"el\", \"en-US\" or \"el,en\"; default: all installed scripts")] string? lang = null,
        [Description("Text to find and click (case/accent-insensitive)")] string? click = null,
        [Description("Which match to click when the text appears several times (1 = first, top to bottom)")] int occurrence = 1,
        [Description("left | right | middle")] string button = "left",
        bool double_click = false,
        CancellationToken ct = default)
        => R.Text("ocr", async c =>
        {
            var shot = await Task.Run(() => Capture(window, monitor, region), c);
            List<OcrLine> lines;
            using (shot.Bmp) lines = await OcrService.RecognizeAsync(shot.Bmp, shot.Area, lang, c);
            var langs = string.Join("+", lines.Select(l => l.Lang).Distinct());
            if (!string.IsNullOrEmpty(click))
            {
                var hit = OcrService.Find(lines, click, occurrence);
                if (hit == null)
                    throw new ToolError(ErrorCodes.NotFound, $"Text {Text.Quote(click)} not found by OCR in {shot.What}. Seen: {Text.Truncate(string.Join(" | ", lines.Select(l => l.Text)), 400)}");
                var (line, b, matches) = hit.Value;
                int x = b.CenterX, y = b.CenterY;
                var btn = R.Button(button);
                return await UiaThread.Instance.Run(() =>
                {
                    var top = R.WindowAt(x, y);
                    Integrity.EnsureCanControl(top);
                    var note = ElementActions.EnsurePointReachable(shot.Hwnd != IntPtr.Zero ? shot.Hwnd : top, x, y);
                    Safety.Highlighter.Flash(b);
                    var obs = Observer.Begin(top);
                    Input.InputSender.Click(x, y, btn, double_click ? 2 : 1);
                    var head = $"clicked OCR text {Text.Quote(line.Text)} at {x},{y} (box @{b}{(matches > 1 ? $", match {Math.Min(occurrence, matches)} of {matches}" : "")}){(note != null ? "; " + note : "")}";
                    return R.Join(head, obs.End());
                }, 30000, c);
            }
            var sb = new StringBuilder();
            sb.Append($"ocr {shot.What} | {lines.Count} lines | {langs}\n");
            foreach (var l in lines.Take(400)) sb.Append(Text.Quote(l.Text)).Append(" @").Append(l.B).Append('\n');
            if (lines.Count > 400) sb.Append($"… {lines.Count - 400} more lines; use region to narrow down\n");
            return sb.ToString().TrimEnd();
        }, ct);
}
