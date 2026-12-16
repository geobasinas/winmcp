using Interop.UIAutomationClient;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Automation;

public enum WebEngine { None, Chromium, Firefox }

/// <summary>Detects browser/Electron/WebView2 content and makes sure its accessibility tree is built.</summary>
public static class WebContent
{
    private static readonly HashSet<IntPtr> Activated = new();
    private static readonly object Lock = new();

    public static WebEngine EngineOf(IntPtr top)
    {
        var cls = Win32.GetClassNameOf(top);
        if (cls.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return WebEngine.Chromium;
        if (cls == "MozillaWindowClass") return WebEngine.Firefox;
        return FindChildByClass(top, "Chrome_RenderWidgetHostHWND").Count > 0 ? WebEngine.Chromium : WebEngine.None;
    }

    public static List<IntPtr> FindChildByClass(IntPtr top, string cls)
    {
        var list = new List<IntPtr>();
        Win32.EnumChildWindows(top, (h, _) =>
        {
            if (Win32.GetClassNameOf(h) == cls) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// Chromium (Chrome, Edge, Electron, WebView2) only builds its web accessibility tree after an assistive client
    /// asks for it. We ask the way screen readers do: WM_GETOBJECT for the UIA root and the MSAA client object on every
    /// render widget, plus an IAccessible request (which Chromium treats as a screen-reader signal).
    /// Returns true when this call activated something for the first time.
    /// </summary>
    public static bool EnsureChromiumAccessibility(IntPtr top, bool force = false)
    {
        var widgets = FindChildByClass(top, "Chrome_RenderWidgetHostHWND");
        widgets.Add(top);
        bool fresh = false;
        foreach (var h in widgets)
        {
            lock (Lock) { if (!Activated.Add(h) && !force) continue; }
            fresh = true;
            try
            {
                Win32.SendMessageTimeout(h, Win32.WM_GETOBJECT, IntPtr.Zero, new IntPtr(-25) /* UiaRootObjectId */, Win32.SMTO_ABORTIFHUNG, 500, out _);
                Win32.SendMessageTimeout(h, Win32.WM_GETOBJECT, IntPtr.Zero, new IntPtr(Win32.OBJID_CLIENT), Win32.SMTO_ABORTIFHUNG, 500, out _);
                var acc = MsaaTree.FromWindow(h);
                if (acc != null) { try { _ = acc.get_accChildCount(); _ = acc.get_accName(0); } catch { } }
            }
            catch (Exception e) { Log.Debug("chromium activation: " + e.Message); }
        }
        lock (Lock) Activated.RemoveWhere(h => !Win32.IsWindow(h));
        return fresh;
    }

    public static bool IsWebDocument(RawNode n) =>
        n.ControlType == ControlTypes.Document && (n.FrameworkId is "Chrome" or "Gecko" || n.ClassName is "Chrome_RenderWidgetHostHWND" || n.Native is MsaaRef);

    /// <summary>The main web document: the largest visible web document node.</summary>
    public static RawNode? MainDocument(RawNode root)
    {
        RawNode? best = null; long bestArea = -1;
        foreach (var n in Enumerable.Repeat(root, 1).Concat(root.Descendants()))
        {
            if (!IsWebDocument(n) || n.Has(NodeStates.Offscreen)) continue;
            long area = n.Bounds.Area;
            if (area > bestArea) { best = n; bestArea = area; }
        }
        return best;
    }

    /// <summary>True when the web document exists but has (almost) no content yet — the tree is still being built.</summary>
    public static bool LooksEmpty(RawNode root)
    {
        var doc = MainDocument(root);
        return doc == null || doc.Children.Count == 0;
    }

    /// <summary>Builds the Firefox content tree through IAccessible2 when UIA does not expose it.</summary>
    public static RawNode? FirefoxContent(IntPtr top, int maxNodes)
    {
        try
        {
            var acc = MsaaTree.FromWindow(top);
            if (acc == null) return null;
            var tree = MsaaTree.Build(acc, top, Math.Max(2000, maxNodes * 20));
            return MainDocument(tree) ?? tree;
        }
        catch (Exception e) { Log.Debug("firefox msaa: " + e.Message); return null; }
    }

    public static IUIAutomationElement? ElementForDocument(RawNode doc) => doc.Native as IUIAutomationElement;
}
