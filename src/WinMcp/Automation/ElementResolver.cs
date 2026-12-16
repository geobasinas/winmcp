using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>Live state of an element read at action time.</summary>
public sealed record ElementProbe(string? Key, int ControlType, string Name, Box Bounds, bool Offscreen);

public interface IElementBackend
{
    /// <summary>Reads the element's current identity, or null when it no longer exists.</summary>
    ElementProbe? Probe(object native);
    /// <summary>Finds live elements in the record's window with the same role, name and automation id.</summary>
    IReadOnlyList<(object Native, ElementProbe Probe)> FindCandidates(ElementRecord rec);
    bool WindowAlive(IntPtr hwnd);
}

public sealed record Resolution(object Native, ElementProbe Probe, bool Reresolved);

/// <summary>
/// Guarantees an id never silently points at the wrong element: the live element must still have the
/// role and name it had in the snapshot; otherwise it is re-found by role+name(+automation id) or the call fails.
/// </summary>
public static class ElementResolver
{
    public static Resolution Resolve(ElementRecord rec, IElementBackend backend, ElementRegistry registry)
    {
        ElementProbe? probe = rec.Native != null ? backend.Probe(rec.Native) : null;
        if (probe != null)
        {
            bool sameKey = rec.Key == null || probe.Key == null || rec.Key == probe.Key;
            if (sameKey && probe.ControlType == rec.ControlType)
            {
                if (SameName(rec.Name, probe.Name)) return new Resolution(rec.Native!, probe, false);
                throw new ToolError(ErrorCodes.StaleElement,
                    $"Element {rec.Describe()} has changed since the snapshot (now {Roles.Of(probe.ControlType)} {Text.Quote(Text.Truncate(probe.Name, 60))}). Take a new snapshot.");
            }
        }

        if (rec.TopHwnd != IntPtr.Zero && !backend.WindowAlive(rec.TopHwnd))
            throw new ToolError(ErrorCodes.WindowClosed, $"The window that contained {rec.Describe()} is closed. Take a new snapshot.");

        var candidates = backend.FindCandidates(rec).Where(c => !c.Probe.Offscreen && SameName(rec.Name, c.Probe.Name) && c.Probe.ControlType == rec.ControlType).ToList();
        (object Native, ElementProbe Probe)? pick = null;
        if (candidates.Count == 1) pick = candidates[0];
        else if (candidates.Count > 1 && !rec.Bounds.IsEmpty)
        {
            var ordered = candidates.Select(c => (c, d: Dist(rec.Bounds, c.Probe.Bounds))).OrderBy(x => x.d).ToList();
            double tolerance = Math.Max(8, Math.Min(rec.Bounds.W, rec.Bounds.H) / 2.0);
            if (ordered[0].d <= tolerance && ordered[1].d > tolerance) pick = ordered[0].c;
        }

        if (pick is { } p)
        {
            registry.Rebind(rec, p.Probe.Key, p.Native, p.Probe.Bounds);
            return new Resolution(p.Native, p.Probe, true);
        }

        string why = candidates.Count > 1 ? $"{candidates.Count} elements now match it" : "it is no longer available";
        throw new ToolError(ErrorCodes.StaleElement, $"Element {rec.Describe()} cannot be used: {why} (the UI changed). Take a new snapshot.");
    }

    public static bool SameName(string? a, string? b) => Text.Clean(a) == Text.Clean(b);

    private static double Dist(Box a, Box b)
    {
        double dx = a.CenterX - b.CenterX, dy = a.CenterY - b.CenterY;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
