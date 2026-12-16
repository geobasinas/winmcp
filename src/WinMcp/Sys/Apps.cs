using System.Runtime.InteropServices;
using System.Text;
using WinMcp.Input;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Sys;

/// <summary>Launching apps and manipulating top-level windows.</summary>
public static class Apps
{
    public static string Launch(string target, string? args, int waitMs, out IntPtr window)
    {
        window = IntPtr.Zero;
        string file, label;
        var expanded = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (File.Exists(expanded) || Directory.Exists(expanded) || expanded.Contains('\\') || expanded.Contains("://") || System.Text.RegularExpressions.Regex.IsMatch(expanded, @"^[A-Za-z][A-Za-z0-9+.\-]+:(?!\\)")
            || expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            file = expanded; label = expanded;
        }
        else
        {
            var hits = StartMenu.Search(expanded, 5);
            if (hits.Count == 0)
                throw new ToolError(ErrorCodes.NotFound, $"No Start Menu app matches {Text.Quote(target)}. Use app(action=\"list_apps\", name=\"...\") to search, or pass a full path.");
            file = "shell:AppsFolder\\" + hits[0].ParsingName;
            label = hits[0].Name;
        }

        var before = Native.WindowFinder.List().Select(w => w.Hwnd).ToHashSet();
        var sei = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = 0x00000040 /* SEE_MASK_NOCLOSEPROCESS */ | 0x00000400 /* SEE_MASK_FLAG_NO_UI */,
            lpVerb = "open", lpFile = file, lpParameters = args, nShow = Win32.SW_SHOWNORMAL,
        };
        if (!Win32.ShellExecuteEx(ref sei))
            throw new ToolError(ErrorCodes.Failed, $"Could not start {Text.Quote(label)}: {new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message}");
        uint pid = 0;
        if (sei.hProcess != IntPtr.Zero) { pid = GetProcessId(sei.hProcess); Win32.CloseHandle(sei.hProcess); }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        WinInfo? found = null;
        while (sw.ElapsedMilliseconds < waitMs)
        {
            Thread.Sleep(100);
            var now = Native.WindowFinder.List();
            found = now.FirstOrDefault(w => !before.Contains(w.Hwnd) && (pid == 0 || w.Pid == pid))
                    ?? now.FirstOrDefault(w => !before.Contains(w.Hwnd) && !string.IsNullOrEmpty(w.Title));
            if (found != null) break;
        }
        if (found == null)
        {
            // Single-instance apps (Settings, Explorer...) reuse an existing window.
            var existing = Native.WindowFinder.Best(Native.WindowFinder.List(), label);
            if (existing != null) found = existing;
        }
        if (found == null) return $"started {Text.Quote(label)}{(pid != 0 ? $" (pid {pid})" : "")}; no window appeared within {waitMs / 1000.0:0.#}s";
        window = found.Hwnd;
        string focus;
        try { focus = Focus.BringToFront(found.Hwnd); } catch (ToolError e) { focus = "not focused: " + e.Message; }
        var info = Native.WindowFinder.Info(found.Hwnd);
        return $"started {Text.Quote(label)} → window {info.Short()} @{info.Bounds} in {sw.ElapsedMilliseconds} ms ({focus})";
    }

    [DllImport("kernel32.dll")] private static extern uint GetProcessId(IntPtr h);

    public static string Focus_(WinInfo w)
    {
        var how = Focus.BringToFront(w.Hwnd);
        return $"focused {w.Short()} ({how})";
    }

    public static string SetState(WinInfo w, string action)
    {
        Integrity.EnsureCanControl(w.Hwnd);
        int cmd = action switch
        {
            "minimize" => Win32.SW_MINIMIZE,
            "maximize" => Win32.SW_MAXIMIZE,
            "restore" => 9 /* SW_RESTORE */,
            _ => throw new ToolError(ErrorCodes.InvalidArgument, "bad state"),
        };
        Win32.ShowWindow(w.Hwnd, cmd);
        Thread.Sleep(150);
        var now = Native.WindowFinder.Info(w.Hwnd);
        return $"{action}d {now.Short()} → {(now.Minimized ? "minimized" : now.Maximized ? "maximized" : "normal")} @{now.Bounds}";
    }

    /// <summary>Moves/resizes using the visible frame (DWM bounds) so the numbers match snapshots and screenshots.</summary>
    public static string Place(WinInfo w, int? x, int? y, int? width, int? height)
    {
        Integrity.EnsureCanControl(w.Hwnd);
        if (w.Minimized || w.Maximized) { Win32.ShowWindow(w.Hwnd, 9); Thread.Sleep(120); w = Native.WindowFinder.Info(w.Hwnd); }
        Win32.GetWindowRect(w.Hwnd, out var r);
        // Offsets between GetWindowRect and the DWM frame (invisible resize borders).
        int dl = w.Bounds.X - r.Left, dt = w.Bounds.Y - r.Top, dr = r.Right - w.Bounds.Right, db = r.Bottom - w.Bounds.Bottom;
        int nx = (x ?? w.Bounds.X) - dl, ny = (y ?? w.Bounds.Y) - dt;
        int nw = (width ?? w.Bounds.W) + dl + dr, nh = (height ?? w.Bounds.H) + dt + db;
        uint flags = Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE;
        if (x == null && y == null) flags |= Win32.SWP_NOMOVE;
        if (width == null && height == null) flags |= Win32.SWP_NOSIZE;
        Win32.SetWindowPos(w.Hwnd, IntPtr.Zero, nx, ny, nw, nh, flags);
        Thread.Sleep(100);
        var now = Native.WindowFinder.Info(w.Hwnd);
        return $"placed {now.Short()} @{now.Bounds}";
    }

    public static string Close(WinInfo w, int waitMs = 2000)
    {
        Integrity.EnsureCanControl(w.Hwnd);
        Win32.PostMessage(w.Hwnd, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < waitMs)
        {
            Thread.Sleep(80);
            if (!Win32.IsWindow(w.Hwnd) || !Win32.IsWindowVisible(w.Hwnd)) return $"closed {w.Short()}";
            // A save-changes prompt owned by the window?
            var popup = Win32.GetLastActivePopup(w.Hwnd);
            if (popup != w.Hwnd && popup != IntPtr.Zero && Win32.IsWindowVisible(popup))
                return $"asked {w.Short()} to close; it is showing a prompt {Text.Quote(Win32.GetWindowTitle(popup))} ({Win32.Hex(popup)}) — snapshot it to answer";
        }
        return $"asked {w.Short()} to close; it is still open";
    }

    public static string ListWindows()
    {
        var sb = new StringBuilder();
        var mons = Displays.List();
        foreach (var w in Native.WindowFinder.List())
        {
            var m = Displays.ForWindow(w.Hwnd, mons);
            sb.Append(w.Short()).Append(" @").Append(w.Bounds)
              .Append(w.Foreground ? " foreground" : "").Append(w.Minimized ? " minimized" : "").Append(w.Maximized ? " maximized" : "")
              .Append(m != null ? $" monitor {m.Index}" : "")
              .Append(Integrity.IsBlocked(w.Hwnd) ? " ADMIN" : "").Append('\n');
        }
        return sb.Length == 0 ? "no windows" : sb.ToString().TrimEnd();
    }
}
