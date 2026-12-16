using System.Drawing;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using WinMcp.Automation;
using WinMcp.Util;

namespace WinMcp.Capture;

public sealed record OcrWord(string Text, Box B);
public sealed record OcrLine(string Text, Box B, IReadOnlyList<OcrWord> Words, string Lang);

/// <summary>Windows.Media.Ocr over a captured bitmap, mapped back to physical screen coordinates.</summary>
public static class OcrService
{
    public static IReadOnlyList<string> Installed() => OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();

    private static List<(OcrEngine Engine, string Tag)> Engines(string? lang)
    {
        var list = new List<(OcrEngine, string)>();
        var avail = OcrEngine.AvailableRecognizerLanguages.ToList();
        if (avail.Count == 0) throw new ToolError(ErrorCodes.NotSupported, "No OCR languages are installed (Settings > Time & language > Language > add a language with the OCR feature).");
        if (string.IsNullOrWhiteSpace(lang) || lang.Equals("auto", StringComparison.OrdinalIgnoreCase) || lang.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            // User-profile engine first, then every other installed language with a different script (e.g. Greek next to English).
            var profile = OcrEngine.TryCreateFromUserProfileLanguages();
            var seenScripts = new HashSet<string>();
            if (profile != null) { list.Add((profile, profile.RecognizerLanguage.LanguageTag)); seenScripts.Add(ScriptOf(profile.RecognizerLanguage.LanguageTag)); }
            foreach (var l in avail)
            {
                var script = ScriptOf(l.LanguageTag);
                if (!lang?.Equals("all", StringComparison.OrdinalIgnoreCase) == true && seenScripts.Contains(script)) continue;
                if (list.Any(e => e.Item2 == l.LanguageTag)) continue;
                var e = OcrEngine.TryCreateFromLanguage(l);
                if (e != null) { list.Add((e, l.LanguageTag)); seenScripts.Add(script); }
            }
            return list;
        }
        foreach (var part in lang.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = avail.FirstOrDefault(l => l.LanguageTag.Equals(part, StringComparison.OrdinalIgnoreCase))
                        ?? avail.FirstOrDefault(l => l.LanguageTag.StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));
            if (match == null) throw new ToolError(ErrorCodes.NotSupported, $"OCR language '{part}' is not installed. Installed: {string.Join(", ", avail.Select(a => a.LanguageTag))}.");
            var e = OcrEngine.TryCreateFromLanguage(match);
            if (e != null) list.Add((e, match.LanguageTag));
        }
        return list;
    }

    private static string ScriptOf(string tag)
    {
        var p = tag.Split('-')[0].ToLowerInvariant();
        return p switch
        {
            "el" => "Grek", "ru" or "uk" or "bg" or "sr" => "Cyrl", "zh" => "Hani", "ja" => "Jpan", "ko" => "Kore", "ar" => "Arab", "he" => "Hebr",
            _ => "Latn",
        };
    }

    public static async Task<List<OcrLine>> RecognizeAsync(Bitmap bmp, Box area, string? lang, CancellationToken ct = default, double? forceScale = null, bool gray = false)
    {
        // Windows OCR works best around 20-40 px text height; small screen captures get upscaled 2x, huge ones fit to the engine limit.
        int maxDim = (int)OcrEngine.MaxImageDimension;
        double scale = 1;
        Bitmap work = bmp;
        int longest = Math.Max(bmp.Width, bmp.Height);
        if (longest * 2 <= maxDim && longest <= 1300) scale = 2;
        else if (longest > maxDim) scale = (double)maxDim / longest;
        if (forceScale is double fs && longest * fs <= maxDim) scale = fs;
        if (scale != 1 || gray)
        {
            work = new Bitmap(Math.Max(1, (int)(bmp.Width * scale)), Math.Max(1, (int)(bmp.Height * scale)), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(work);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            if (gray)
            {
                // Luminance with stretched contrast: helps with light text on tinted buttons.
                var cm = new System.Drawing.Imaging.ColorMatrix(new[]
                {
                    new[] { 0.45f, 0.45f, 0.45f, 0, 0 }, new[] { 0.88f, 0.88f, 0.88f, 0, 0 }, new[] { 0.17f, 0.17f, 0.17f, 0, 0 },
                    new[] { 0f, 0, 0, 1, 0 }, new[] { -0.25f, -0.25f, -0.25f, 0, 1 },
                });
                using var ia = new System.Drawing.Imaging.ImageAttributes();
                ia.SetColorMatrix(cm);
                g.DrawImage(bmp, new Rectangle(0, 0, work.Width, work.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
            }
            else g.DrawImage(bmp, new Rectangle(0, 0, work.Width, work.Height));
        }
        var bgra = ImageTools.ToBgra(work, out int w, out int h);
        if (!ReferenceEquals(work, bmp)) work.Dispose();
        using var sb = SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);

        var merged = new List<OcrLine>();
        foreach (var (engine, tag) in Engines(lang))
        {
            ct.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(sb).AsTask(ct);
            foreach (var line in result.Lines)
            {
                var words = line.Words.Select(wd => new OcrWord(wd.Text, Map(wd.BoundingRect, scale, area))).ToList();
                if (words.Count == 0) continue;
                var box = words.Skip(1).Aggregate(words[0].B, (acc, x) => Union(acc, x.B));
                var text = JoinWords(line.Text, words);
                var ol = new OcrLine(text, box, words, tag);
                // Merge engines: keep the better reading for overlapping lines.
                int idx = merged.FindIndex(m => Overlap(m.B, box) > 0.5);
                if (idx < 0) merged.Add(ol);
                else if (Score(ol.Text) > Score(merged[idx].Text)) merged[idx] = ol;
            }
        }
        merged.Sort((a, b) => Math.Abs(a.B.Y - b.B.Y) < Math.Max(4, Math.Min(a.B.H, b.B.H) / 2) ? a.B.X.CompareTo(b.B.X) : a.B.Y.CompareTo(b.B.Y));
        return merged;
    }

    // Engines for CJK return words without spaces; Latin/Greek lines keep spaces.
    private static string JoinWords(string lineText, List<OcrWord> words) => string.IsNullOrWhiteSpace(lineText) ? string.Join(" ", words.Select(w => w.Text)) : lineText;

    private static double Score(string s)
    {
        double sc = 0;
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c)) sc += 1;
            else if (c is '?' or '�' or '|' or '~' or '^') sc -= 2;
        }
        return sc;
    }

    private static Box Map(Windows.Foundation.Rect r, double scale, Box area) =>
        new(area.X + (int)Math.Round(r.X / scale), area.Y + (int)Math.Round(r.Y / scale), Math.Max(1, (int)Math.Round(r.Width / scale)), Math.Max(1, (int)Math.Round(r.Height / scale)));

    private static Box Union(Box a, Box b) => Box.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    private static double Overlap(Box a, Box b)
    {
        var i = a.Intersect(b);
        if (i.IsEmpty) return 0;
        return (double)i.Area / Math.Max(1, Math.Min(a.Area, b.Area));
    }

    /// <summary>Finds text (accent/case-insensitive, may span words) and returns its box. Prefers exact word-boundary matches.</summary>
    public static (OcrLine Line, Box B, int Matches)? Find(IReadOnlyList<OcrLine> lines, string query, int occurrence = 1)
    {
        var q = Text.Fold(query);
        if (q.Length == 0) return null;
        var hits = new List<(OcrLine, Box, int Rank)>();
        foreach (var line in lines)
        {
            var w = line.Words;
            for (int i = 0; i < w.Count; i++)
            {
                var acc = "";
                for (int j = i; j < w.Count && acc.Length <= q.Length + 2; j++)
                {
                    acc = j == i ? Text.Fold(w[j].Text) : acc + " " + Text.Fold(w[j].Text);
                    int rank = acc == q ? 0 : acc.StartsWith(q) && j == i ? 1 : acc.Contains(q) ? 2 : -1;
                    if (rank >= 0)
                    {
                        var b = w[i].B;
                        for (int k = i + 1; k <= j; k++) b = Union(b, w[k].B);
                        hits.Add((line, b, rank));
                        break;
                    }
                }
            }
            if (!hits.Any(h => h.Item1 == line) && Text.Fold(line.Text).Contains(q)) hits.Add((line, line.B, 3));
        }
        if (hits.Count == 0) return null;
        var ordered = hits.OrderBy(h => h.Rank).ThenBy(h => h.Item2.Y).ThenBy(h => h.Item2.X).ToList();
        int best = ordered[0].Rank;
        var same = ordered.Where(h => h.Rank == best).ToList();
        var pick = same[Math.Clamp(occurrence - 1, 0, same.Count - 1)];
        return (pick.Item1, pick.Item2, same.Count);
    }
}
