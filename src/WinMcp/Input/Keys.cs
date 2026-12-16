using WinMcp.Util;

namespace WinMcp.Input;

/// <summary>One key: a virtual-key code, or a character to be resolved against the active keyboard layout.</summary>
public readonly record struct KeyStroke(ushort Vk, bool Extended, char? Char = null)
{
    public override string ToString() => Char is { } c ? c.ToString() : KeyParser.NameOf(Vk);
}

public sealed record KeyChord(IReadOnlyList<KeyStroke> Modifiers, KeyStroke Key)
{
    public override string ToString() => string.Join("+", Modifiers.Select(m => m.ToString()).Append(Key.ToString()));
}

/// <summary>Parses shortcut strings like "ctrl+shift+s", "win+r", "alt+f4 enter" into chords.</summary>
public static class KeyParser
{
    public const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_RETURN = 0x0D, VK_TAB = 0x09,
        VK_BACK = 0x08, VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_DELETE = 0x2E, VK_HOME = 0x24, VK_END = 0x23, VK_RCONTROL = 0xA3, VK_RMENU = 0xA5,
        VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_LMENU = 0xA4;

    private static readonly Dictionary<string, KeyStroke> Mods = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = new(VK_CONTROL, false), ["control"] = new(VK_CONTROL, false), ["ctl"] = new(VK_CONTROL, false), ["strg"] = new(VK_CONTROL, false),
        ["lctrl"] = new(VK_LCONTROL, false), ["rctrl"] = new(VK_RCONTROL, true),
        ["shift"] = new(VK_SHIFT, false), ["lshift"] = new(VK_LSHIFT, false), ["rshift"] = new(VK_RSHIFT, false),
        ["alt"] = new(VK_MENU, false), ["lalt"] = new(VK_LMENU, false), ["ralt"] = new(VK_RMENU, true), ["option"] = new(VK_MENU, false),
        ["win"] = new(VK_LWIN, true), ["windows"] = new(VK_LWIN, true), ["super"] = new(VK_LWIN, true), ["meta"] = new(VK_LWIN, true),
        ["cmd"] = new(VK_LWIN, true), ["lwin"] = new(VK_LWIN, true), ["rwin"] = new(VK_RWIN, true), ["start"] = new(VK_LWIN, true),
    };

    private static readonly Dictionary<string, KeyStroke> Named = BuildNamed();

    private static Dictionary<string, KeyStroke> BuildNamed()
    {
        var d = new Dictionary<string, KeyStroke>(StringComparer.OrdinalIgnoreCase);
        void A(ushort vk, bool ext, params string[] names) { foreach (var n in names) d[n] = new KeyStroke(vk, ext); }
        void C(char c, params string[] names) { foreach (var n in names) d[n] = new KeyStroke(0, false, c); }
        A(VK_RETURN, false, "enter", "return", "ret", "cr");
        A(VK_TAB, false, "tab");
        A(VK_ESCAPE, false, "esc", "escape");
        A(VK_SPACE, false, "space", "spacebar", "spc");
        A(VK_BACK, false, "backspace", "bksp", "back", "bs");
        A(VK_DELETE, true, "delete", "del");
        A(0x2D, true, "insert", "ins");
        A(VK_HOME, true, "home");
        A(VK_END, true, "end");
        A(0x21, true, "pageup", "pgup", "prior", "page_up");
        A(0x22, true, "pagedown", "pgdn", "next", "page_down");
        A(0x26, true, "up", "arrowup", "uparrow");
        A(0x28, true, "down", "arrowdown", "downarrow");
        A(0x25, true, "left", "arrowleft", "leftarrow");
        A(0x27, true, "right", "arrowright", "rightarrow");
        A(0x14, false, "capslock", "caps");
        A(0x90, true, "numlock");
        A(0x91, false, "scrolllock");
        A(0x2C, true, "printscreen", "prtsc", "prtscn", "print", "snapshot");
        A(0x13, false, "pause", "break");
        A(0x5D, true, "apps", "menu", "contextmenu", "context");
        A(0xAD, true, "volumemute", "mute");
        A(0xAE, true, "volumedown", "voldown");
        A(0xAF, true, "volumeup", "volup");
        A(0xB0, true, "medianext", "nexttrack");
        A(0xB1, true, "mediaprev", "mediaprevious", "prevtrack");
        A(0xB2, true, "mediastop");
        A(0xB3, true, "playpause", "mediaplaypause", "play");
        A(0xA6, true, "browserback");
        A(0xA7, true, "browserforward");
        A(0xA8, true, "browserrefresh");
        A(0xAC, true, "browserhome");
        A(0x6A, false, "multiply", "nummultiply");
        A(0x6B, false, "add", "numadd", "numplus");
        A(0x6D, false, "subtract", "numsubtract", "numminus");
        A(0x6E, false, "decimal", "numdecimal");
        A(0x6F, true, "divide", "numdivide");
        for (int i = 1; i <= 24; i++) A((ushort)(0x6F + i), false, "f" + i);
        for (int i = 0; i <= 9; i++) A((ushort)(0x60 + i), false, "num" + i, "numpad" + i);
        C('+', "plus"); C('-', "minus", "dash", "hyphen"); C(',', "comma"); C('.', "period", "dot"); C('/', "slash");
        C('\\', "backslash"); C(';', "semicolon"); C('\'', "quote", "apostrophe"); C('`', "backquote", "grave", "backtick");
        C('[', "lbracket", "bracketleft"); C(']', "rbracket", "bracketright"); C('=', "equals", "equal");
        return d;
    }

    public static bool IsModifier(ushort vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or VK_RWIN or VK_LSHIFT or VK_RSHIFT or VK_LCONTROL or VK_RCONTROL or VK_LMENU or VK_RMENU;

    public static string NameOf(ushort vk)
    {
        if (vk is >= 0x41 and <= 0x5A || vk is >= 0x30 and <= 0x39) return ((char)vk).ToString().ToLowerInvariant();
        foreach (var kv in Mods) if (kv.Value.Vk == vk) return kv.Key;
        foreach (var kv in Named) if (kv.Value.Vk == vk && kv.Value.Char == null) return kv.Key;
        return "vk" + vk.ToString("X2");
    }

    /// <summary>Splits a sequence: chords are separated by spaces or commas ("ctrl+a ctrl+c", "alt, f, s").</summary>
    public static List<KeyChord> ParseSequence(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) throw new ToolError(ErrorCodes.InvalidArgument, "Empty key sequence.");
        var parts = new List<string>();
        var cur = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            bool sep = char.IsWhiteSpace(ch) || ch == ',';
            // a literal "," or " " right after a '+' is the key itself
            if (sep && cur.Length > 0 && cur[^1] == '+') { cur.Append(ch == ',' ? "comma" : "space"); continue; }
            if (sep && cur.Length == 0 && ch == ',' && (i + 1 == s.Length || char.IsWhiteSpace(s[i + 1])) && (i == 0 || char.IsWhiteSpace(s[i - 1])))
            { parts.Add("comma"); continue; }
            if (sep) { if (cur.Length > 0) { parts.Add(cur.ToString()); cur.Clear(); } continue; }
            cur.Append(ch);
        }
        if (cur.Length > 0) parts.Add(cur.ToString());
        return parts.Select(ParseChord).ToList();
    }

    public static KeyChord ParseChord(string s)
    {
        var t = s.Trim();
        if (t.Length == 0) throw new ToolError(ErrorCodes.InvalidArgument, "Empty key.");
        var tokens = new List<string>();
        if (t.Length == 1) tokens.Add(t);
        else
        {
            int start = 0;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] != '+' || i == start) continue; // '+' at token start is a literal plus
                tokens.Add(t[start..i]);
                start = i + 1;
            }
            if (start < t.Length) tokens.Add(t[start..]);
            else if (t.EndsWith("+") && start == t.Length) tokens.Add("+");
        }
        var mods = new List<KeyStroke>();
        KeyStroke? key = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i].Trim();
            bool last = i == tokens.Count - 1;
            if (tok.Equals("altgr", StringComparison.OrdinalIgnoreCase) && !last)
            {
                mods.Add(new KeyStroke(VK_CONTROL, false)); mods.Add(new KeyStroke(VK_MENU, false)); continue;
            }
            if (Mods.TryGetValue(tok, out var m))
            {
                if (last) key = m; else mods.Add(m);
                continue;
            }
            if (!last) throw new ToolError(ErrorCodes.InvalidArgument, $"'{tok}' in '{s}' is not a modifier. Modifiers are ctrl, shift, alt, win; put the main key last, e.g. ctrl+shift+t.");
            key = ParseKey(tok, s);
        }
        if (key == null) throw new ToolError(ErrorCodes.InvalidArgument, $"No key in '{s}'.");
        if (key.Value.Vk == 0x2E && mods.Any(m => m.Vk is VK_CONTROL or VK_LCONTROL) && mods.Any(m => m.Vk is VK_MENU or VK_LMENU))
            throw new ToolError(ErrorCodes.NotSupported, "Ctrl+Alt+Delete is the secure attention sequence and cannot be sent by applications.");
        return new KeyChord(mods, key.Value);
    }

    private static KeyStroke ParseKey(string tok, string whole)
    {
        if (Named.TryGetValue(tok, out var k)) return k;
        if (tok.Length == 1)
        {
            char c = tok[0];
            if (c is >= 'a' and <= 'z') return new KeyStroke((ushort)char.ToUpperInvariant(c), false);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return new KeyStroke(c, false);
            return new KeyStroke(0, false, c);
        }
        if (tok.StartsWith("vk", StringComparison.OrdinalIgnoreCase) && ushort.TryParse(tok[2..].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? tok[4..] : tok[2..], System.Globalization.NumberStyles.HexNumber, null, out var vk) && vk is > 0 and < 256)
            return new KeyStroke(vk, false);
        throw new ToolError(ErrorCodes.InvalidArgument, $"Unknown key '{tok}' in '{whole}'. Use names like enter, tab, esc, f5, up, pagedown, home, delete, win, or a single character.");
    }
}
