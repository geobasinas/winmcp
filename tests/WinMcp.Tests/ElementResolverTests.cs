using WinMcp.Automation;
using WinMcp.Util;

namespace WinMcp.Tests;

public class ElementResolverTests
{
    private sealed class Live
    {
        public string Key = "";
        public int Type;
        public string Name = "";
        public Box Bounds;
        public bool Offscreen;
        public bool Gone;
        public ElementProbe Probe() => new(Key, Type, Name, Bounds, Offscreen);
    }

    private sealed class FakeBackend : IElementBackend
    {
        public List<Live> Elements = new();
        public bool Alive = true;
        public ElementProbe? Probe(object native) => native is Live l && !l.Gone ? l.Probe() : null;
        public IReadOnlyList<(object Native, ElementProbe Probe)> FindCandidates(ElementRecord rec) =>
            Elements.Where(e => !e.Gone && e.Type == rec.ControlType).Select(e => ((object)e, e.Probe())).ToList();
        public bool WindowAlive(IntPtr hwnd) => Alive;
    }

    private static (ElementRegistry Reg, ElementRecord Rec, Live El, FakeBackend B) Setup(string name = "Save", int type = ControlTypes.Button)
    {
        var el = new Live { Key = "u1", Type = type, Name = name, Bounds = new Box(100, 100, 80, 24) };
        var b = new FakeBackend(); b.Elements.Add(el);
        var reg = new ElementRegistry();
        var rec = reg.Register(new RawNode { ControlType = type, Name = name, Key = el.Key, Native = el, Bounds = el.Bounds }, 77);
        return (reg, rec, el, b);
    }

    [Fact]
    public void Unchanged_element_resolves_directly()
    {
        var (reg, rec, el, b) = Setup();
        var r = ElementResolver.Resolve(rec, b, reg);
        Assert.Same(el, r.Native);
        Assert.False(r.Reresolved);
    }

    [Fact]
    public void Moved_element_with_same_identity_still_resolves()
    {
        var (reg, rec, el, b) = Setup();
        el.Bounds = new Box(400, 300, 80, 24);
        Assert.Same(el, ElementResolver.Resolve(rec, b, reg).Native);
    }

    [Fact]
    public void Element_that_now_shows_something_else_fails_instead_of_acting()
    {
        var (reg, rec, el, b) = Setup();
        el.Name = "Delete"; // same runtime object, different meaning (recycled virtualized row etc.)
        var e = Assert.Throws<ToolError>(() => ElementResolver.Resolve(rec, b, reg));
        Assert.Equal(ErrorCodes.StaleElement, e.Code);
        Assert.Contains("new snapshot", e.Message);
    }

    [Fact]
    public void Recreated_element_is_re_resolved_and_id_rebound()
    {
        var (reg, rec, el, b) = Setup();
        el.Gone = true;
        var fresh = new Live { Key = "u2", Type = ControlTypes.Button, Name = "Save", Bounds = new Box(102, 101, 80, 24) };
        b.Elements.Add(fresh);
        var r = ElementResolver.Resolve(rec, b, reg);
        Assert.Same(fresh, r.Native);
        Assert.True(r.Reresolved);
        Assert.Equal("u2", rec.Key);
        // The same id keeps working afterwards without another re-resolve.
        Assert.False(ElementResolver.Resolve(rec, b, reg).Reresolved);
        // And a later snapshot of the new element maps back to the same id.
        Assert.Equal(rec.Id, reg.Register(new RawNode { ControlType = ControlTypes.Button, Name = "Save", Key = "u2" }, 77).Id);
    }

    [Fact]
    public void Ambiguous_re_resolution_fails()
    {
        var (reg, rec, el, b) = Setup();
        el.Gone = true;
        b.Elements.Add(new Live { Key = "a", Type = ControlTypes.Button, Name = "Save", Bounds = new Box(500, 100, 80, 24) });
        b.Elements.Add(new Live { Key = "b", Type = ControlTypes.Button, Name = "Save", Bounds = new Box(100, 500, 80, 24) });
        var e = Assert.Throws<ToolError>(() => ElementResolver.Resolve(rec, b, reg));
        Assert.Equal(ErrorCodes.StaleElement, e.Code);
        Assert.Contains("2 elements", e.Message);
    }

    [Fact]
    public void Several_candidates_but_one_at_the_original_place_is_picked()
    {
        var (reg, rec, el, b) = Setup();
        el.Gone = true;
        var near = new Live { Key = "n", Type = ControlTypes.Button, Name = "Save", Bounds = new Box(101, 100, 80, 24) };
        b.Elements.Add(near);
        b.Elements.Add(new Live { Key = "f", Type = ControlTypes.Button, Name = "Save", Bounds = new Box(600, 500, 80, 24) });
        Assert.Same(near, ElementResolver.Resolve(rec, b, reg).Native);
    }

    [Fact]
    public void Candidate_with_other_role_or_name_is_never_used()
    {
        var (reg, rec, el, b) = Setup();
        el.Gone = true;
        b.Elements.Add(new Live { Key = "x", Type = ControlTypes.Button, Name = "Save as", Bounds = el.Bounds });
        b.Elements.Add(new Live { Key = "y", Type = ControlTypes.Hyperlink, Name = "Save", Bounds = el.Bounds });
        Assert.Equal(ErrorCodes.StaleElement, Assert.Throws<ToolError>(() => ElementResolver.Resolve(rec, b, reg)).Code);
    }

    [Fact]
    public void Offscreen_candidate_is_not_used()
    {
        var (reg, rec, el, b) = Setup();
        el.Gone = true;
        b.Elements.Add(new Live { Key = "z", Type = ControlTypes.Button, Name = "Save", Bounds = el.Bounds, Offscreen = true });
        Assert.Equal(ErrorCodes.StaleElement, Assert.Throws<ToolError>(() => ElementResolver.Resolve(rec, b, reg)).Code);
    }

    [Fact]
    public void Closed_window_is_reported_as_such()
    {
        var (reg, rec, el, b) = Setup();
        el.Gone = true;
        b.Alive = false;
        Assert.Equal(ErrorCodes.WindowClosed, Assert.Throws<ToolError>(() => ElementResolver.Resolve(rec, b, reg)).Code);
    }

    [Fact]
    public void Whitespace_differences_in_names_do_not_count_as_changes()
    {
        var (reg, rec, el, b) = Setup("Save  file");
        el.Name = " Save file ";
        Assert.False(ElementResolver.Resolve(rec, b, reg).Reresolved);
    }
}
