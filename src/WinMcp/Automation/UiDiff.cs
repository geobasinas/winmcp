namespace WinMcp.Automation;

public sealed record DiffResult(int Added, int Removed, int Changed, IReadOnlyList<string> Lines, bool Overflow)
{
    public bool IsEmpty => Added == 0 && Removed == 0 && Changed == 0;
}

/// <summary>Diffs two compact snapshots of the same window by element id.</summary>
public static class UiDiff
{
    /// <param name="before">id → (signature, display line) of the previous snapshot.</param>
    /// <param name="after">the new snapshot in document order.</param>
    public static DiffResult Compute(IReadOnlyDictionary<int, (string Sig, string Line)> before,
        IReadOnlyList<(int Id, string Sig, string Line)> after, int maxLines = 30)
    {
        var lines = new List<string>();
        int added = 0, changed = 0, removed = 0;
        var seen = new HashSet<int>();
        foreach (var (id, sig, line) in after)
        {
            seen.Add(id);
            if (!before.TryGetValue(id, out var old)) { added++; Add(lines, "+ " + line, maxLines); }
            else if (old.Sig != sig) { changed++; Add(lines, "~ " + line, maxLines); }
        }
        foreach (var kv in before)
        {
            if (seen.Contains(kv.Key)) continue;
            removed++;
            Add(lines, "- " + ShortLine(kv.Value.Line), maxLines);
        }
        bool overflow = added + changed + removed > maxLines;
        return new DiffResult(added, removed, changed, lines, overflow);
    }

    private static void Add(List<string> lines, string s, int max)
    {
        if (lines.Count < max) lines.Add(s);
    }

    private static string ShortLine(string line)
    {
        int at = line.IndexOf(" @", StringComparison.Ordinal);
        return at > 0 ? line[..at] : line;
    }
}
