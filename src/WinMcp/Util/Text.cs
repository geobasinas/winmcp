using System.Globalization;
using System.Text;

namespace WinMcp.Util;

public static class Text
{
    public static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Length <= max) return s;
        return s[..Math.Max(0, max - 1)] + "…";
    }

    /// <summary>Single-line, whitespace-collapsed version of a UI string.</summary>
    public static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch) || ch == '\u200b' || ch == '\u200e' || ch == '\u200f' || ch == '\u202a' || ch == '\u202c')
            {
                if (ch == '\u200b' || ch == '\u200e' || ch == '\u200f' || ch == '\u202a' || ch == '\u202c') continue;
                space = sb.Length > 0;
                continue;
            }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>Quote a string for the compact tree format.</summary>
    public static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>Case-, accent- and width-insensitive normalisation used for fuzzy matching (handles Greek tonos etc.).</summary>
    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.EnclosingMark) continue;
            sb.Append(char.ToLowerInvariant(ch));
        }
        return Clean(sb.ToString().Normalize(NormalizationForm.FormC).Replace('ς', 'σ'));
    }

    public static int ApproxTokens(string s) => (s.Length + 3) / 4;
}
