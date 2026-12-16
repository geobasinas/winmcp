using WinMcp.Automation;
namespace WinMcp;
public static class Diag
{
    [STAThread]
    public static int Run(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length > 1 && args[0] == "ocr")
        {
            Box area;
            System.Drawing.Bitmap bmp;
            if (args[1].Count(ch => ch == ',') == 3) { var p = args[1].Split(',').Select(int.Parse).ToArray(); area = new Box(p[0], p[1], p[2], p[3]); bmp = Capture.ScreenCapture.CaptureArea(area); }
            else bmp = Capture.ScreenCapture.CaptureWindow(Native.WindowFinder.Resolve(args[1]).Hwnd, out area, out _);
            foreach (var (sc, gray) in new (double?, bool)[] { (null, false), (1, false), (3, false), (4, false), (2, true), (3, true), (4, true) })
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var lines = Capture.OcrService.RecognizeAsync(bmp, area, null, default, sc, gray).GetAwaiter().GetResult();
                Console.WriteLine($"scale={sc?.ToString() ?? "auto"} gray={gray} {sw.ElapsedMilliseconds}ms lines={lines.Count} :: " + string.Join(" | ", lines.Select(l => l.Text)));
            }
            return 0;
        }
        if (args.Length > 0 && args[0] == "snap")
        {
            var req = new SnapshotRequest { Window = args.Length > 1 ? args[1] : null, Scope = args.Length > 2 ? args[2] : "window" };
            for (int i = 0; i < 3; i++)
            {
                var r = UiaThread.Instance.Run(() => Snapshotter.Instance.Take(req), 60000).GetAwaiter().GetResult();
                if (i == 2) Console.WriteLine(r.Text);
                Console.WriteLine($"ms={r.Ms:0} nodes={r.Nodes} raw={r.RawNodes} chars={r.Text.Length} tokens~{Util.Text.ApproxTokens(r.Text)}");
            }
        }
        if (args.Length > 0 && args[0] == "raw")
        {
            var w = Native.WindowFinder.Resolve(args[1]);
            UiaThread.Instance.Run(() => { var r = Snapshotter.Instance.FetchWindow(w.Hwnd); Dump(r, 0); }, 60000).GetAwaiter().GetResult();
        }
        if (args.Length > 0 && args[0] == "kids")
        {
            var w = Native.WindowFinder.Resolve(args[1]);
            Native.Win32.EnumChildWindows(w.Hwnd, (h, _) => { Console.WriteLine($"{Native.Win32.Hex(h)} {Native.Win32.GetClassNameOf(h)} vis={Native.Win32.IsWindowVisible(h)}"); return true; }, IntPtr.Zero);
        }
        if (args.Length > 0 && args[0] == "msaa")
        {
            var w = Native.WindowFinder.Resolve(args[1]);
            var hs = WebContent.FindChildByClass(w.Hwnd, "Chrome_RenderWidgetHostHWND"); hs.Add(w.Hwnd);
            foreach (var h in hs)
            {
                var acc = MsaaTree.FromWindow(h);
                if (acc == null) { Console.WriteLine("no acc"); continue; }
                var t = MsaaTree.Build(acc, h, 3000);
                Console.WriteLine($"{Native.Win32.Hex(h)} msaa nodes={t.CountAll()}");
                if (args.Length > 2) Dump(t, 0);
            }
        }
        if (args.Length > 0 && args[0] == "poke")
        {
            var w = Native.WindowFinder.Resolve(args[1]);
            UiaThread.Instance.Run(() =>
            {
                var el = Uia.FromHandle(w.Hwnd);
                var all = el.FindAll(Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, Uia.A.CreateTrueCondition());
                for (int i = 0; i < all.Length; i++)
                {
                    var e = all.GetElement(i);
                    int lo = int.Parse(args[2]), hi = int.Parse(args[3]);
                    for (int id = lo; id <= hi; id++)
                    {
                        try { if (id < 20000) e.GetCurrentPattern(id); else e.GetCurrentPropertyValue(id); } catch { }
                    }
                }
            }, 60000).GetAwaiter().GetResult();
        }
        if (args.Length > 0 && args[0] == "walk")
        {
            var w = Native.WindowFinder.Resolve(args[1]);
            UiaThread.Instance.Run(() =>
            {
                var walker = Uia.A.RawViewWalker;
                void Rec(Interop.UIAutomationClient.IUIAutomationElement e, int d)
                {
                    if (d > 40) return;
                    Console.WriteLine(new string(' ', d) + $"{e.CurrentLocalizedControlType} '{e.CurrentName}' cls={e.CurrentClassName} fw={e.CurrentFrameworkId}");
                    var c = walker.GetFirstChildElement(e);
                    while (c != null) { Rec(c, d + 1); c = walker.GetNextSiblingElement(c); }
                }
                Rec(Uia.FromHandle(w.Hwnd), 0);
            }, 60000).GetAwaiter().GetResult();
        }
        if (args.Length > 0 && args[0] == "spi")
        {
            bool on = args[1] == "on";
            Console.WriteLine(Native.Win32.SystemParametersInfo(0x0047, on ? 1u : 0u, IntPtr.Zero, 3));
        }
        return 0;
    }

    static void Dump(RawNode n, int d)
    {
        Console.WriteLine(new string(' ', d) + $"{Roles.Of(n)} '{n.Name}' v='{n.Value}' cls={n.ClassName} fw={n.FrameworkId} {n.Bounds} st={n.States} act={n.Actions}");
        foreach (var c in n.Children) Dump(c, d + 1);
    }
}
