using System.Runtime.InteropServices;
using WinMcp.Native;
using WinMcp.Safety;
using WinMcp.Util;

namespace WinMcp.Input;

public enum MouseButton { Left, Right, Middle }

/// <summary>Real input via SendInput. Coordinates are physical pixels in the virtual-screen space.</summary>
public static class InputSender
{
    private static readonly int InputSize = Marshal.SizeOf<INPUT>();
    private static readonly IntPtr Marker = new(0x574D4350); // dwExtraInfo tag "WMCP" so our own input is recognisable

    private static void Send(params INPUT[] inputs)
    {
        Safety.EmergencyStop.ThrowIfStopped();
        if (inputs.Length == 0) return;
        uint sent = Win32.SendInput((uint)inputs.Length, inputs, InputSize);
        if (sent != inputs.Length)
        {
            int err = Marshal.GetLastWin32Error();
            throw new ToolError(ErrorCodes.Failed, err == 5
                ? "Windows blocked the input (access denied). The target is probably an administrator window or the secure desktop (UAC/lock screen)."
                : $"SendInput sent {sent}/{inputs.Length} events (error {err}). The desktop may be locked or a secure prompt is showing.");
        }
    }

    private static INPUT Mouse(uint flags, int dx = 0, int dy = 0, int data = 0) => new()
    {
        type = Win32.INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Marker } },
    };

    private static INPUT Key(ushort vk, bool up, bool ext) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)Win32.MapVirtualKey(vk, 0), dwFlags = (up ? Win32.KEYEVENTF_KEYUP : 0) | (ext ? Win32.KEYEVENTF_EXTENDEDKEY : 0), dwExtraInfo = Marker } },
    };

    private static INPUT Unicode(char c, bool up) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = c, dwFlags = Win32.KEYEVENTF_UNICODE | (up ? Win32.KEYEVENTF_KEYUP : 0), dwExtraInfo = Marker } },
    };

    public static bool IsOurs(IntPtr extraInfo) => extraInfo == Marker;

    public static void MoveTo(int x, int y)
    {
        var vs = Displays.VirtualScreen();
        int nx = (int)Math.Round((x - vs.X) * 65535.0 / Math.Max(1, vs.W - 1));
        int ny = (int)Math.Round((y - vs.Y) * 65535.0 / Math.Max(1, vs.H - 1));
        Send(Mouse(Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK, nx, ny));
        if (Win32.GetCursorPos(out var p) && (p.X != x || p.Y != y)) Win32.SetCursorPos(x, y);
    }

    private static (uint down, uint up) Flags(MouseButton b)
    {
        bool swapped = Win32.GetSystemMetrics(Win32.SM_SWAPBUTTON) != 0;
        return b switch
        {
            MouseButton.Left => swapped ? (Win32.MOUSEEVENTF_RIGHTDOWN, Win32.MOUSEEVENTF_RIGHTUP) : (Win32.MOUSEEVENTF_LEFTDOWN, Win32.MOUSEEVENTF_LEFTUP),
            MouseButton.Right => swapped ? (Win32.MOUSEEVENTF_LEFTDOWN, Win32.MOUSEEVENTF_LEFTUP) : (Win32.MOUSEEVENTF_RIGHTDOWN, Win32.MOUSEEVENTF_RIGHTUP),
            _ => (Win32.MOUSEEVENTF_MIDDLEDOWN, Win32.MOUSEEVENTF_MIDDLEUP),
        };
    }

    public static void Click(int x, int y, MouseButton button = MouseButton.Left, int count = 1, IReadOnlyList<KeyStroke>? modifiers = null)
    {
        MoveTo(x, y);
        Thread.Sleep(15);
        var (down, up) = Flags(button);
        HoldModifiers(modifiers, () =>
        {
            for (int i = 0; i < Math.Max(1, count); i++)
            {
                Send(Mouse(down), Mouse(up));
                if (i + 1 < count) Thread.Sleep(30);
            }
        });
    }

    public static void ButtonDown(MouseButton b) => Send(Mouse(Flags(b).down));
    public static void ButtonUp(MouseButton b) => Send(Mouse(Flags(b).up));

    /// <summary>Scrolls with the wheel. Positive <paramref name="notches"/> = down/right.</summary>
    public static void Wheel(int x, int y, int notches, bool horizontal, IReadOnlyList<KeyStroke>? modifiers = null)
    {
        MoveTo(x, y);
        Thread.Sleep(10);
        HoldModifiers(modifiers, () =>
        {
            int steps = Math.Abs(notches);
            for (int i = 0; i < steps; i++)
            {
                int delta = horizontal ? (notches > 0 ? 120 : -120) : (notches > 0 ? -120 : 120);
                Send(Mouse(horizontal ? Win32.MOUSEEVENTF_HWHEEL : Win32.MOUSEEVENTF_WHEEL, 0, 0, delta));
                Thread.Sleep(12);
            }
        });
    }

    public static void Drag(int x1, int y1, int x2, int y2, MouseButton button = MouseButton.Left, int durationMs = 400, IReadOnlyList<KeyStroke>? modifiers = null)
    {
        MoveTo(x1, y1);
        Thread.Sleep(40);
        HoldModifiers(modifiers, () =>
        {
            ButtonDown(button);
            try
            {
                Thread.Sleep(80);
                // small initial nudge so apps recognise the drag start (drag threshold)
                MoveTo(x1 + Math.Sign(x2 - x1) * 6, y1 + Math.Sign(y2 - y1) * 6);
                int steps = Math.Clamp(durationMs / 15, 8, 80);
                for (int i = 1; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    double e = t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;
                    MoveTo((int)Math.Round(x1 + (x2 - x1) * e), (int)Math.Round(y1 + (y2 - y1) * e));
                    Thread.Sleep(Math.Max(1, durationMs / steps));
                }
                MoveTo(x2, y2);
                Thread.Sleep(100);
            }
            finally { ButtonUp(button); }
        });
    }

    private static void HoldModifiers(IReadOnlyList<KeyStroke>? mods, Action body)
    {
        if (mods == null || mods.Count == 0) { body(); return; }
        foreach (var m in mods) Send(Key(m.Vk, false, m.Extended));
        try { body(); }
        finally { for (int i = mods.Count - 1; i >= 0; i--) Win32.SendInput(1, new[] { Key(mods[i].Vk, true, mods[i].Extended) }, InputSize); }
    }

    /// <summary>Sends a chord such as ctrl+shift+s. Characters are resolved through the target's keyboard layout.</summary>
    public static void SendChord(KeyChord chord, IntPtr targetHwnd)
    {
        var mods = chord.Modifiers.ToList();
        var key = chord.Key;
        if (key.Char is char c)
        {
            var hkl = Win32.GetKeyboardLayout(Win32.GetWindowThreadProcessId(targetHwnd == IntPtr.Zero ? Win32.GetForegroundWindow() : targetHwnd, out _));
            short scan = Win32.VkKeyScanEx(c, hkl);
            if (scan == -1)
            {
                if (mods.Count == 0) { TypeText(c.ToString()); return; }
                throw new ToolError(ErrorCodes.NotSupported, $"Character '{c}' has no key on the current keyboard layout.");
            }
            key = new KeyStroke((ushort)(scan & 0xFF), false);
            int shiftState = (scan >> 8) & 0xFF;
            if ((shiftState & 1) != 0 && !mods.Any(m => m.Vk == KeyParser.VK_SHIFT)) mods.Add(new KeyStroke(KeyParser.VK_SHIFT, false));
            if ((shiftState & 2) != 0 && !mods.Any(m => m.Vk == KeyParser.VK_CONTROL)) mods.Add(new KeyStroke(KeyParser.VK_CONTROL, false));
            if ((shiftState & 4) != 0 && !mods.Any(m => m.Vk == KeyParser.VK_MENU)) mods.Add(new KeyStroke(KeyParser.VK_MENU, false));
        }
        var list = new List<INPUT>();
        foreach (var m in mods) list.Add(Key(m.Vk, false, m.Extended));
        list.Add(Key(key.Vk, false, key.Extended));
        list.Add(Key(key.Vk, true, key.Extended));
        for (int i = mods.Count - 1; i >= 0; i--) list.Add(Key(mods[i].Vk, true, mods[i].Extended));
        Send(list.ToArray());
    }

    public static void Press(ushort vk, bool extended = false) => Send(Key(vk, false, extended), Key(vk, true, extended));

    /// <summary>Types text as Unicode keystrokes (layout independent). Newlines become Enter, tabs become Tab.</summary>
    public static void TypeText(string text, CancellationToken ct = default, int chunk = 24)
    {
        var batch = new List<INPUT>(chunk * 2);
        int i = 0;
        while (i < text.Length)
        {
            ct.ThrowIfCancellationRequested();
            batch.Clear();
            int n = 0;
            while (i < text.Length && n < chunk)
            {
                char c = text[i++];
                if (c == '\r') { if (i < text.Length && text[i] == '\n') continue; c = '\n'; }
                if (c == '\n') { batch.Add(Key(KeyParser.VK_RETURN, false, false)); batch.Add(Key(KeyParser.VK_RETURN, true, false)); }
                else if (c == '\t') { batch.Add(Key(KeyParser.VK_TAB, false, false)); batch.Add(Key(KeyParser.VK_TAB, true, false)); }
                else { batch.Add(Unicode(c, false)); batch.Add(Unicode(c, true)); }
                n++;
            }
            Send(batch.ToArray());
            if (i < text.Length) Thread.Sleep(8);
        }
    }

    /// <summary>Releases any modifier or mouse button that is still held down (e.g. after an emergency stop).</summary>
    public static void ReleaseAll()
    {
        var ups = new List<INPUT>();
        foreach (ushort vk in new ushort[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, KeyParser.VK_LWIN, KeyParser.VK_RWIN })
            if ((Win32.GetAsyncKeyState(vk) & 0x8000) != 0) ups.Add(Key(vk, true, vk is 0xA3 or 0xA5 or KeyParser.VK_LWIN or KeyParser.VK_RWIN));
        if ((Win32.GetAsyncKeyState(0x01) & 0x8000) != 0) ups.Add(Mouse(Win32.MOUSEEVENTF_LEFTUP));
        if ((Win32.GetAsyncKeyState(0x02) & 0x8000) != 0) ups.Add(Mouse(Win32.MOUSEEVENTF_RIGHTUP));
        if ((Win32.GetAsyncKeyState(0x04) & 0x8000) != 0) ups.Add(Mouse(Win32.MOUSEEVENTF_MIDDLEUP));
        if (ups.Count > 0) Win32.SendInput((uint)ups.Count, ups.ToArray(), InputSize);
    }
}
