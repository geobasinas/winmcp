using WinMcp.Input;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Safety;

/// <summary>
/// Global kill switch. The hotkey (default Ctrl+Alt+Shift+S) cancels everything in flight and makes every
/// tool fail until it is pressed again.
/// </summary>
public static class EmergencyStop
{
    private static volatile bool _stopped;
    private static CancellationTokenSource _cts = new();
    private static readonly object Lock = new();
    public static bool IsStopped => _stopped;
    public static string HotkeyText { get; private set; } = "";
    public static CancellationToken Token { get { lock (Lock) return _cts.Token; } }

    public static void ThrowIfStopped()
    {
        if (_stopped)
            throw new ToolError(ErrorCodes.Paused, $"The user pressed the emergency-stop hotkey ({HotkeyText}); all automation is halted. Do not retry; ask the user. They resume it by pressing {HotkeyText} again.");
    }

    public static void Stop(string why)
    {
        lock (Lock)
        {
            _stopped = true;
            _cts.Cancel();
            _cts = new CancellationTokenSource();
        }
        try { InputSender.ReleaseAll(); } catch { }
        Log.Warn("EMERGENCY STOP: " + why);
        Beep(true);
    }

    public static void Resume()
    {
        _stopped = false;
        Log.Info("Automation resumed by hotkey.");
        Beep(false);
    }

    public static bool Register(string hotkey)
    {
        if (string.IsNullOrWhiteSpace(hotkey) || hotkey.Equals("none", StringComparison.OrdinalIgnoreCase)) return false;
        var chord = KeyParser.ParseChord(hotkey);
        uint mods = Win32.MOD_NOREPEAT;
        foreach (var m in chord.Modifiers)
            mods |= m.Vk switch { KeyParser.VK_CONTROL or KeyParser.VK_LCONTROL or KeyParser.VK_RCONTROL => Win32.MOD_CONTROL, KeyParser.VK_MENU or KeyParser.VK_LMENU or KeyParser.VK_RMENU => Win32.MOD_ALT,
                KeyParser.VK_SHIFT or KeyParser.VK_LSHIFT or KeyParser.VK_RSHIFT => Win32.MOD_SHIFT, _ => Win32.MOD_WIN };
        uint vk = chord.Key.Vk;
        if (chord.Key.Char is char c) vk = (uint)(Win32.VkKeyScanEx(c, Win32.GetKeyboardLayout(0)) & 0xFF);
        HotkeyText = chord.ToString();
        var mt = MessageThread.Instance;
        mt.Start();
        mt.Hotkey += id => { if (id == 0x5717) { if (_stopped) Resume(); else Stop("hotkey"); } };
        bool ok = mt.Invoke(() => Win32.RegisterHotKey(mt.Hwnd, 0x5717, mods, vk)).GetAwaiter().GetResult();
        if (!ok) Log.Warn($"Could not register emergency-stop hotkey {HotkeyText} (already used by another program?).");
        else Log.Info($"Emergency-stop hotkey: {HotkeyText}");
        return ok;
    }

    private static void Beep(bool stop)
    {
        try { _ = Task.Run(() => { if (stop) { Console.Beep(880, 120); Console.Beep(440, 220); } else Console.Beep(660, 120); }); } catch { }
    }
}
