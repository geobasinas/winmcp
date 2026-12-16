using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Input;

/// <summary>Brings windows to the foreground despite the foreground lock, and verifies focus before keystrokes.</summary>
public static class Focus
{
    public static bool IsForeground(IntPtr top) => Win32.RootOf(Win32.GetForegroundWindow()) == Win32.RootOf(top);

    /// <summary>Returns a short description of the technique that worked, or throws FOCUS_FAILED.</summary>
    public static string BringToFront(IntPtr hwnd, int timeoutMs = 1500)
    {
        var top = Win32.RootOf(hwnd);
        if (!Win32.IsWindow(top)) throw new ToolError(ErrorCodes.WindowClosed, "The window no longer exists.");
        Integrity.EnsureCanControl(top);
        if (Win32.IsIconic(top)) { Win32.ShowWindow(top, Win32.SW_RESTORE); Wait(top, 300); }
        if (IsForeground(top)) return "already foreground";

        Win32.AllowSetForegroundWindow(-1);
        Win32.LockSetForegroundWindow(Win32.LSFW_UNLOCK);
        if (Win32.SetForegroundWindow(top) && Wait(top, 250)) return "SetForegroundWindow";

        // Injecting any input makes this process the "last input" owner, which lifts the foreground lock.
        try { InputSender.Press(0xE8); } catch { }
        if (Win32.SetForegroundWindow(top) && Wait(top, 250)) return "SetForegroundWindow after input";

        var fg = Win32.GetForegroundWindow();
        uint fgThread = Win32.GetWindowThreadProcessId(fg, out _);
        uint me = Win32.GetCurrentThreadId();
        uint target = Win32.GetWindowThreadProcessId(top, out _);
        bool a1 = fgThread != me && Win32.AttachThreadInput(me, fgThread, true);
        bool a2 = target != me && target != fgThread && Win32.AttachThreadInput(me, target, true);
        try
        {
            Win32.BringWindowToTop(top);
            Win32.SetForegroundWindow(top);
            Win32.SetActiveWindow(top);
        }
        finally
        {
            if (a1) Win32.AttachThreadInput(me, fgThread, false);
            if (a2) Win32.AttachThreadInput(me, target, false);
        }
        if (Wait(top, 300)) return "AttachThreadInput";

        Win32.ShowWindow(top, Win32.SW_MINIMIZE);
        Win32.ShowWindow(top, Win32.SW_RESTORE);
        if (Wait(top, Math.Max(300, timeoutMs - 800))) return "minimize/restore";

        throw new ToolError(ErrorCodes.FocusFailed,
            $"Could not bring {Text.Quote(Win32.GetWindowTitle(top))} to the foreground (Windows focus-stealing protection; foreground is {Text.Quote(Win32.GetWindowTitle(Win32.GetForegroundWindow()))}). Nothing was typed.");
    }

    private static bool Wait(IntPtr top, int ms)
    {
        var until = Environment.TickCount64 + ms;
        do
        {
            if (IsForeground(top)) return true;
            Thread.Sleep(20);
        } while (Environment.TickCount64 < until);
        return IsForeground(top);
    }

    /// <summary>Throws unless <paramref name="top"/> is the foreground window right now.</summary>
    public static void EnsureForeground(IntPtr top, string what)
    {
        if (IsForeground(top)) return;
        var fg = Win32.RootOf(Win32.GetForegroundWindow());
        throw new ToolError(ErrorCodes.FocusFailed,
            $"Refusing to {what}: the target window lost the foreground to {Text.Quote(Win32.GetWindowTitle(fg))} ({Win32.GetProcessName(Win32.GetPid(fg))}). Nothing was sent.");
    }
}
