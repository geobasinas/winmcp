using WinMcp.Automation;
using WinMcp.Capture;
using WinMcp.Input;
using WinMcp.Util;

namespace WinMcp.Tests;

public class UiDiffTests
{
    [Fact]
    public void Reports_added_removed_and_changed_but_not_moves()
    {
        var before = new Dictionary<int, (string Sig, string Line)>
        {
            [1] = ("window \"A\"", "[1] window \"A\" @0,0,10,10"),
            [2] = ("button \"OK\"", "[2] button \"OK\" @1,1,5,5"),
            [3] = ("edit \"Name\" =\"\"", "[3] edit \"Name\" @1,1,5,5"),
            [4] = ("text \"Old\"", "[4] text \"Old\" @1,1,5,5"),
        };
        var after = new List<(int, string, string)>
        {
            (1, "window \"A\"", "[1] window \"A\" @0,0,10,10"),
            (2, "button \"OK\"", "[2] button \"OK\" @50,50,5,5"),
            (3, "edit \"Name\" =\"Bob\"", "[3] edit \"Name\" =\"Bob\" @1,1,5,5"),
            (5, "dialog \"Saved\"", "[5] dialog \"Saved\" @1,1,5,5"),
        };
        var d = UiDiff.Compute(before, after);
        Assert.Equal(1, d.Added);
        Assert.Equal(1, d.Removed);
        Assert.Equal(1, d.Changed);
        Assert.Contains(d.Lines, l => l.Contains("Saved"));
        Assert.Contains(d.Lines, l => l.Contains("Bob"));
        Assert.DoesNotContain(d.Lines, l => l.Contains("\"OK\""));
    }
}

public class KeyParserTests
{
    [Fact]
    public void Parses_chords_with_modifiers()
    {
        var c = KeyParser.ParseChord("ctrl+shift+s");
        Assert.Equal(2, c.Modifiers.Count);
        Assert.Equal("s", c.Key.ToString(), ignoreCase: true);
    }

    [Fact]
    public void Parses_windows_key_alone_and_in_chords()
    {
        Assert.Equal(KeyParser.VK_LWIN, KeyParser.ParseChord("win").Key.Vk);
        Assert.Contains(KeyParser.ParseChord("win+d").Modifiers, m => m.Vk == KeyParser.VK_LWIN);
    }

    [Fact]
    public void Parses_sequences()
    {
        var s = KeyParser.ParseSequence("ctrl+k ctrl+s");
        Assert.Equal(2, s.Count);
        Assert.Equal(3, KeyParser.ParseSequence("down down enter").Count);
    }

    [Theory]
    [InlineData("f5")] [InlineData("pagedown")] [InlineData("esc")] [InlineData("alt+f4")] [InlineData("ctrl+plus")] [InlineData("vk0x41")]
    public void Parses_named_keys(string k) => KeyParser.ParseChord(k);

    [Fact]
    public void Rejects_ctrl_alt_del_and_unknown_names()
    {
        Assert.Throws<ToolError>(() => KeyParser.ParseChord("ctrl+alt+del"));
        Assert.Throws<ToolError>(() => KeyParser.ParseChord("ctrl+banana"));
    }
}

public class OcrMatchTests
{
    private static OcrLine Line(string text, int y)
    {
        int x = 0;
        var words = text.Split(' ').Select(w => { var b = new Box(x, y, w.Length * 10, 20); x += w.Length * 10 + 10; return new OcrWord(w, b); }).ToList();
        return new OcrLine(text, new Box(0, y, x, 20), words, "el-GR");
    }

    [Fact]
    public void Finds_greek_text_ignoring_accents_and_case()
    {
        var lines = new[] { Line("Contact form", 0), Line("Γεια σου κόσμε — Greek text", 40) };
        var hit = OcrService.Find(lines, "ΚΟΣΜΕ");
        Assert.NotNull(hit);
        Assert.Equal(40, hit!.Value.B.Y);
    }

    [Fact]
    public void Multi_word_match_spans_words()
    {
        var hit = OcrService.Find(new[] { Line("Save as copy now", 0) }, "as copy");
        Assert.NotNull(hit);
        Assert.Equal(50, hit!.Value.B.X);
        Assert.Equal(70, hit.Value.B.W);
    }

    [Fact]
    public void Exact_word_beats_substring_and_occurrence_picks_later_matches()
    {
        var lines = new[] { Line("Saved files", 0), Line("Save", 40), Line("Save", 80) };
        Assert.Equal(40, OcrService.Find(lines, "save")!.Value.B.Y);
        Assert.Equal(80, OcrService.Find(lines, "save", 2)!.Value.B.Y);
        Assert.Equal(2, OcrService.Find(lines, "save")!.Value.Matches);
    }

    [Fact]
    public void Missing_text_returns_null() => Assert.Null(OcrService.Find(new[] { Line("Hello", 0) }, "world"));
}

public class BoxTests
{
    [Fact]
    public void Intersect_and_contains()
    {
        var a = new Box(0, 0, 100, 100);
        var b = new Box(50, 50, 100, 100);
        Assert.Equal(new Box(50, 50, 50, 50), a.Intersect(b));
        Assert.True(a.Contains(99, 99));
        Assert.False(a.Contains(100, 100));
        Assert.True(a.Intersect(new Box(200, 200, 5, 5)).IsEmpty);
    }
}
