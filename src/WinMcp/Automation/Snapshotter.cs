using System.Diagnostics;
using System.Text;
using Interop.UIAutomationClient;
using WinMcp.Input;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Automation;

public sealed class SnapshotRequest
{
    public string? Window { get; set; }
    /// <summary>window | desktop | web</summary>
    public string Scope { get; set; } = "window";
    public int? Root { get; set; }
    public int MaxNodes { get; set; } = 250;
    public bool IncludeOffscreen { get; set; }
    public bool Header { get; set; } = true;
}

public sealed class SnapshotResult
{
    public string Text { get; set; } = "";
    public int Nodes { get; set; }
    public int RawNodes { get; set; }
    public int Truncated { get; set; }
    public double Ms { get; set; }
    public IntPtr Hwnd { get; set; }
    public CompactResult? Compact { get; set; }
    public List<(int Id, string Sig, string Line)> Lines { get; set; } = new();
}

/// <summary>Takes snapshots (on the UIA thread), assigns ids, and remembers the last snapshot per window for diffs.</summary>
public sealed class Snapshotter
{
    public static Snapshotter Instance { get; } = new();
    public ElementRegistry Registry { get; } = new();
    private readonly Dictionary<IntPtr, Dictionary<int, (string Sig, string Line)>> _last = new();
    private readonly object _lock = new();

    public int DefaultMaxNodes { get; set; } = 250;

    /// <summary>Fetches the raw tree of a window, including web content (Chromium activation, Firefox IA2 fallback).</summary>
    /// <summary>Set by <see cref="FetchWindow"/> when it had to do something visible (UIA thread only).</summary>
    public string? LastFetchNote { get; private set; }

    public RawNode FetchWindow(IntPtr top, IUIAutomationElement? start = null, int maxRaw = 15000)
    {
        LastFetchNote = null;
        var engine = start == null ? WebContent.EngineOf(top) : WebEngine.None;
        bool fresh = engine == WebEngine.Chromium && WebContent.EnsureChromiumAccessibility(top);
        var el = start ?? Uia.FromHandle(top);
        RawNode raw = Build(el, maxRaw);
        if (engine == WebEngine.Chromium && WebContent.LooksEmpty(raw) && HostsWebContent(top, el))
        {
            // Chromium builds its tree asynchronously after activation; give it a moment.
            raw = WaitForContent(el, raw, maxRaw, fresh ? 3000 : 600);
            if (WebContent.LooksEmpty(raw))
            {
                // An activation sent while the window was still starting up can be lost: ask again on a fresh element.
                WebContent.EnsureChromiumAccessibility(top, force: true);
                el = start ?? Uia.FromHandle(top);
                raw = WaitForContent(el, Build(el, maxRaw), maxRaw, 1500);
            }
            if (WebContent.LooksEmpty(raw) && !Focus.IsForeground(top))
            {
                // A Chromium window that has never been visible (opened behind other windows) has no page tree yet.
                try
                {
                    Focus.BringToFront(top);
                    LastFetchNote = "brought to front: the page had not been rendered while hidden";
                    raw = WaitForContent(el, raw, maxRaw, 3000);
                }
                catch (ToolError e) { Log.Debug("chromium bring-forward: " + e.Message); }
            }
        }
        else if (engine == WebEngine.Firefox && WebContent.LooksEmpty(raw))
        {
            var content = WebContent.FirefoxContent(top, maxRaw);
            if (content != null) Graft(raw, content);
        }
        return raw;
    }

    private static RawNode WaitForContent(IUIAutomationElement el, RawNode raw, int maxRaw, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms && WebContent.LooksEmpty(raw))
        {
            Thread.Sleep(120);
            raw = Build(el, maxRaw);
        }
        return raw;
    }

    private static bool HostsWebContent(IntPtr top, IUIAutomationElement el)
    {
        if (HasRenderWidget(top)) return true;
        try
        {
            var cond = Uia.A.CreatePropertyCondition(30012 /* ClassName */, "WebView");
            return el.FindFirst(TreeScope.TreeScope_Descendants, cond) != null;
        }
        catch { return false; }
    }

    private static bool HasRenderWidget(IntPtr top) => WebContent.FindChildByClass(top, "Chrome_RenderWidgetHostHWND").Any(h => Win32.IsWindowVisible(h));

    private static RawNode Build(IUIAutomationElement el, int maxRaw)
    {
        var cached = el.BuildUpdatedCache(Uia.TreeRequest);
        return UiaTreeBuilder.Build(cached, maxRaw);
    }

    /// <summary>Replaces an empty web document placeholder (or appends) with the MSAA-built content.</summary>
    private static void Graft(RawNode raw, RawNode content)
    {
        var doc = WebContent.MainDocument(raw);
        if (doc != null && doc.Children.Count == 0)
        {
            doc.Children.AddRange(content.Children);
            return;
        }
        // Firefox's UIA tree may contain no document at all: attach the IA2 content under the window.
        raw.Children.Add(content);
    }

    public SnapshotResult Take(SnapshotRequest req)
    {
        var sw = Stopwatch.StartNew();
        int max = req.MaxNodes > 0 ? req.MaxNodes : DefaultMaxNodes;
        if (string.Equals(req.Scope, "desktop", StringComparison.OrdinalIgnoreCase) && req.Root == null)
            return TakeDesktop(max, req.IncludeOffscreen, sw);

        RawNode raw;
        IntPtr top;
        string scopeNote = "";
        if (req.Root is int rootId)
        {
            var rec = Registry.Get(rootId);
            var res = ElementResolver.Resolve(rec, CompositeBackend.Instance, Registry);
            top = rec.TopHwnd;
            if (res.Native is IUIAutomationElement ue) raw = FetchWindow(top, ue);
            else if (res.Native is MsaaRef mr) raw = MsaaTree.Build(mr.Acc, mr.Hwnd, 20000);
            else throw new ToolError(ErrorCodes.NotSupported, "Cannot expand this element.");
            scopeNote = $" | subtree of [{rootId}]";
        }
        else
        {
            var w = WindowFinder.Resolve(req.Window);
            top = w.Hwnd;
            if (w.Minimized) throw new ToolError(ErrorCodes.InvalidArgument, $"Window {w.Short()} is minimized; restore it first with app(action=\"restore\").");
            raw = FetchWindow(top);
            if (LastFetchNote != null) scopeNote += " | " + LastFetchNote;
        }

        bool web = string.Equals(req.Scope, "web", StringComparison.OrdinalIgnoreCase);
        if (web)
        {
            var doc = WebContent.MainDocument(raw)
                ?? throw new ToolError(ErrorCodes.NotFound, $"No web page content found in {Text.Quote(Win32.GetWindowTitle(top))}. Use scope=\"window\".");
            raw = doc;
            scopeNote += " | web content only";
        }

        var clip = ClipFor(top);
        var compact = TreeCompactor.Compact(raw, new CompactOptions { MaxNodes = max, IncludeOffscreen = req.IncludeOffscreen, Clip = clip });
        var result = Finish(compact, top, req.Header, scopeNote, sw, remember: req.Root == null && !web);
        result.RawNodes = compact.RawCount;
        return result;
    }

    private static Box? ClipFor(IntPtr top)
    {
        var vs = Displays.VirtualScreen();
        var wb = WindowFinder.Info(top).Bounds;
        var c = wb.IsEmpty ? vs : wb.Intersect(vs);
        return c.IsEmpty ? vs : c;
    }

    private SnapshotResult Finish(CompactResult compact, IntPtr top, bool header, string note, Stopwatch sw, bool remember)
    {
        AssignIds(compact, top);
        var body = TreeFormatter.Render(compact);
        var lines = compact.All().Select(n => (n.Id, TreeFormatter.Signature(n), TreeFormatter.Line(n))).ToList();
        if (remember)
            lock (_lock) _last[top] = lines.ToDictionary(l => l.Id, l => (l.Item2, l.Item3));
        sw.Stop();
        var sb = new StringBuilder(body.Length + 200);
        if (header) sb.Append(Header(top, compact, sw.Elapsed.TotalMilliseconds, note)).Append('\n');
        sb.Append(body);
        return new SnapshotResult
        {
            Text = sb.ToString(), Nodes = compact.Emitted, RawNodes = compact.RawCount, Truncated = compact.Truncated,
            Ms = sw.Elapsed.TotalMilliseconds, Hwnd = top, Compact = compact, Lines = lines,
        };
    }

    public void AssignIds(CompactResult compact, IntPtr top)
    {
        foreach (var n in compact.All())
        {
            var rec = Registry.Register(n.Src, top, n.Name);
            n.Id = rec.Id;
        }
    }

    private static string Header(IntPtr top, CompactResult c, double ms, string note)
    {
        var w = WindowFinder.Info(top);
        var sb = new StringBuilder();
        sb.Append("window ").Append(Text.Quote(Text.Truncate(w.Title, 80))).Append(' ').Append(w.Process).Append(' ').Append(w.Handle)
          .Append(" @").Append(w.Bounds.ToString());
        if (!w.Foreground) sb.Append(" (background)");
        if (Integrity.IsBlocked(top)) sb.Append(" (ADMIN window: input blocked)");
        sb.Append(" | ").Append(c.Emitted).Append(" elements");
        if (c.Truncated > 0) sb.Append(", truncated");
        sb.Append(note);
        var focused = c.All().FirstOrDefault(n => n.Src.Has(NodeStates.Focused));
        if (focused != null) sb.Append(" | focus [").Append(focused.Id).Append(']');
        return sb.ToString();
    }

    /// <summary>Snapshot of the whole desktop: foreground window gets most of the budget, other visible windows a share each, plus the taskbar.</summary>
    private SnapshotResult TakeDesktop(int max, bool includeOffscreen, Stopwatch sw)
    {
        var windows = WindowFinder.List();
        var visible = new List<WinInfo>();
        var covered = new List<Box>();
        var minimized = new List<WinInfo>();
        var vs = Displays.VirtualScreen();
        foreach (var w in windows)
        {
            if (w.Minimized) { minimized.Add(w); continue; }
            if (!w.Bounds.Intersects(vs)) continue;
            bool hidden = covered.Any(c => c.Contains(w.Bounds.X, w.Bounds.Y) && c.Contains(w.Bounds.Right - 1, w.Bounds.Bottom - 1));
            if (!hidden) visible.Add(w);
            covered.Add(w.Bounds);
        }
        var sb = new StringBuilder();
        int total = 0, raw = 0, truncated = 0;
        var allLines = new List<(int, string, string)>();
        int share = visible.Count == 0 ? max : Math.Max(30, max / (visible.Count + 1));
        bool first = true;
        foreach (var w in visible)
        {
            int budget = first ? Math.Max(share, max - share * (visible.Count - 1) - 30) : share;
            first = false;
            try
            {
                var rawTree = FetchWindow(w.Hwnd);
                var c = TreeCompactor.Compact(rawTree, new CompactOptions { MaxNodes = budget, IncludeOffscreen = includeOffscreen, Clip = w.Bounds.Intersect(vs) });
                var r = Finish(c, w.Hwnd, true, "", Stopwatch.StartNew(), remember: true);
                sb.Append(r.Text);
                total += r.Nodes; raw += r.RawNodes; truncated += r.Truncated;
                allLines.AddRange(r.Lines);
            }
            catch (ToolError) { throw; }
            catch (Exception e) { sb.Append("window ").Append(w.Short()).Append(" (unreadable: ").Append(e.Message).Append(")\n"); }
        }
        var tb = Win32.FindWindow("Shell_TrayWnd", null);
        if (tb != IntPtr.Zero)
        {
            try
            {
                var c = TreeCompactor.Compact(FetchWindow(tb), new CompactOptions { MaxNodes = 40, Clip = vs });
                var r = Finish(c, tb, false, "", Stopwatch.StartNew(), remember: true);
                sb.Append("taskbar\n").Append(r.Text);
                total += r.Nodes; allLines.AddRange(r.Lines);
            }
            catch { }
        }
        if (minimized.Count > 0)
            sb.Append("minimized: ").Append(string.Join("; ", minimized.Select(m => m.Short()))).Append('\n');
        sw.Stop();
        var head = $"desktop | {visible.Count} visible windows | {total} elements{(truncated > 0 ? ", truncated" : "")}\n";
        return new SnapshotResult { Text = head + sb, Nodes = total, RawNodes = raw, Truncated = truncated, Ms = sw.Elapsed.TotalMilliseconds, Lines = allLines };
    }

    /// <summary>Re-snapshots a window and returns what changed since the last snapshot of it (or null if it was never snapshotted).</summary>
    public (DiffResult Diff, SnapshotResult Snap)? Observe(IntPtr top, int maxNodes)
    {
        Dictionary<int, (string, string)>? before;
        lock (_lock) _last.TryGetValue(top, out before);
        if (!Win32.IsWindow(top)) return null;
        var snap = Take(new SnapshotRequest { Window = Win32.Hex(top), MaxNodes = maxNodes, Header = true });
        if (before == null) return (new DiffResult(snap.Nodes, 0, 0, Array.Empty<string>(), true), snap);
        var diff = UiDiff.Compute(before, snap.Lines);
        return (diff, snap);
    }

    public bool HasBaseline(IntPtr top) { lock (_lock) return _last.ContainsKey(top); }
    public void Forget(IntPtr top) { lock (_lock) _last.Remove(top); }
}
