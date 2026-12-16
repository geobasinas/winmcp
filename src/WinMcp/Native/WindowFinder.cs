using System.Text;
using WinMcp.Automation;
using WinMcp.Util;

namespace WinMcp.Native;

public sealed record WinInfo(IntPtr Hwnd, string Title, string Class, uint Pid, string Process, Box Bounds,
    bool Minimized, bool Maximized, bool Foreground, bool Topmost, IntPtr Owner)
{
    public string Handle => Win32.Hex(Hwnd);
    public string Short() => $"{Text.Quote(Text.Truncate(Title, 70))} ({Process}, {Handle})";
}

/// <summary>Top-level window enumeration and lookup.</summary>
public static class WindowFinder
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "WinMcpOverlay", "WinMcpMsg", "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow", "ForegroundStaging", "MultitaskingViewFrame", "XamlExplorerHostIslandWindow", "TaskListThumbnailWnd",
    };

    public static WinInfo Info(IntPtr h)
    {
        var r = Win32.GetVisibleBounds(h);
        long ex = Win32.GetExStyle(h);
        uint pid = Win32.GetPid(h);
        return new WinInfo(h, Win32.GetWindowTitle(h), Win32.GetClassNameOf(h), pid, Win32.GetProcessName(pid),
            Box.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), Win32.IsIconic(h), Win32.IsZoomed(h), Win32.GetForegroundWindow() == h,
            (ex & Win32.WS_EX_TOPMOST) != 0, Win32.GetWindow(h, Win32.GW_OWNER));
    }

    /// <summary>Visible application windows in z-order (topmost first).</summary>
    /// <param name="includeCloaked">Include windows cloaked by the shell (e.g. on other virtual desktops).</param>
    public static List<WinInfo> List(bool includeCloaked = false)
    {
        var result = new List<WinInfo>();
        uint self = Win32.GetCurrentProcessId();
        Win32.EnumWindows((h, _) =>
        {
            try
            {
                if (!Win32.IsWindowVisible(h)) return true;
                var cls = Win32.GetClassNameOf(h);
                if (ShellClasses.Contains(cls)) return true;
                long ex = Win32.GetExStyle(h);
                var title = Win32.GetWindowTitle(h);
                if (title.Length == 0) return true;
                if ((ex & Win32.WS_EX_TOOLWINDOW) != 0 && (ex & Win32.WS_EX_APPWINDOW) == 0) return true;
                if (Win32.IsCloaked(h) && !(includeCloaked && VirtualDesktops.IsOnOtherDesktop(h))) return true;
                var info = Info(h);
                if (info.Pid == self && cls.StartsWith("WinMcp", StringComparison.Ordinal)) return true;
                if (info.Bounds.IsEmpty && !info.Minimized) return true;
                result.Add(info);
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public static bool IsAlive(IntPtr h) => h != IntPtr.Zero && Win32.IsWindow(h);

    /// <summary>
    /// Resolves a window selector: empty/"foreground"/"active", a handle ("0x1A2B" or decimal), "pid:1234",
    /// or text matched against title, process name and class (accent- and case-insensitive).
    /// </summary>
    public static WinInfo Resolve(string? selector)
    {
        var s = selector?.Trim() ?? "";
        if (s.Length == 0 || s.Equals("foreground", StringComparison.OrdinalIgnoreCase) || s.Equals("active", StringComparison.OrdinalIgnoreCase))
        {
            var fg = Win32.GetForegroundWindow();
            if (fg == IntPtr.Zero) throw new ToolError(ErrorCodes.WindowNotFound, "No foreground window.");
            return Info(Win32.RootOf(fg));
        }
        if (s.Equals("desktop", StringComparison.OrdinalIgnoreCase)) return Info(Win32.GetShellWindow());
        if (s.Equals("taskbar", StringComparison.OrdinalIgnoreCase))
        {
            var tb = Win32.FindWindow("Shell_TrayWnd", null);
            if (tb != IntPtr.Zero) return Info(tb);
        }
        if (TryParseHandle(s, out var h))
        {
            if (!IsAlive(h)) throw new ToolError(ErrorCodes.WindowClosed, $"Window {s} no longer exists. Call app(action=\"list\") or snapshot to see current windows.");
            return Info(h);
        }
        var all = List(includeCloaked: false);
        if (s.StartsWith("pid:", StringComparison.OrdinalIgnoreCase) && uint.TryParse(s[4..], out var pid))
        {
            var byPid = all.FirstOrDefault(w => w.Pid == pid);
            return byPid ?? throw new ToolError(ErrorCodes.WindowNotFound, $"No visible window for process {pid}.");
        }
        var best = Best(all, s);
        if (best != null) return best;
        throw new ToolError(ErrorCodes.WindowNotFound,
            $"No window matches {Text.Quote(s)}. Open windows: " + string.Join("; ", all.Take(12).Select(w => w.Short())));
    }

    public static WinInfo? Best(IReadOnlyList<WinInfo> all, string query)
    {
        var q = Text.Fold(query);
        var qProc = q.EndsWith(".exe") ? q[..^4] : q;
        WinInfo? best = null;
        int bestScore = 0;
        foreach (var w in all)
        {
            var t = Text.Fold(w.Title);
            var p = Text.Fold(Path.GetFileNameWithoutExtension(w.Process));
            int score = 0;
            if (t == q) score = 100;
            else if (p == qProc) score = 80;
            else if (t.StartsWith(q, StringComparison.Ordinal)) score = 70;
            else if (t.EndsWith(q, StringComparison.Ordinal)) score = 65;
            else if (t.Contains(q, StringComparison.Ordinal)) score = 50;
            else if (p.StartsWith(qProc, StringComparison.Ordinal)) score = 40;
            else if (Text.Fold(w.Class) == q) score = 30;
            if (score > bestScore) { best = w; bestScore = score; } // z-order: first (most recent) wins ties
        }
        return best;
    }

    public static bool TryParseHandle(string s, out IntPtr h)
    {
        h = IntPtr.Zero;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out var v)) { h = new IntPtr(v); return true; }
        if (s.All(char.IsDigit) && s.Length >= 3 && long.TryParse(s, out v) && Win32.IsWindow(new IntPtr(v))) { h = new IntPtr(v); return true; }
        return false;
    }
}
