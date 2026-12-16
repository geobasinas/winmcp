using WinMcp.Automation;
using WinMcp.Util;
using static WinMcp.Tests.T;

namespace WinMcp.Tests;

public class ElementRegistryTests
{
    [Fact]
    public void Same_element_keeps_its_id_across_snapshots()
    {
        var reg = new ElementRegistry();
        var b = Button("OK");
        var id1 = reg.Register(b, 1).Id;
        var again = new RawNode { ControlType = ControlTypes.Button, Name = "OK", Key = b.Key };
        Assert.Equal(id1, reg.Register(again, 1).Id);
    }

    [Fact]
    public void Recycled_element_with_a_new_name_gets_a_new_id()
    {
        var reg = new ElementRegistry();
        var row = Button("Alpha");
        var id1 = reg.Register(row, 1).Id;
        var recycled = new RawNode { ControlType = ControlTypes.Button, Name = "Beta", Key = row.Key };
        var rec2 = reg.Register(recycled, 1);
        Assert.NotEqual(id1, rec2.Id);
        Assert.Equal("Alpha", reg.Get(id1).Name);
    }

    [Fact]
    public void Ids_are_short_sequential_numbers()
    {
        var reg = new ElementRegistry();
        Assert.Equal(1, reg.Register(Button("A"), 1).Id);
        Assert.Equal(2, reg.Register(Button("B"), 1).Id);
    }

    [Fact]
    public void Reused_runtime_key_with_another_role_gets_a_new_id()
    {
        var reg = new ElementRegistry();
        var b = Button("OK");
        var id1 = reg.Register(b, 1).Id;
        var other = new RawNode { ControlType = ControlTypes.Edit, Name = "OK", Key = b.Key };
        Assert.NotEqual(id1, reg.Register(other, 1).Id);
    }

    [Fact]
    public void Unknown_id_fails_with_snapshot_hint()
    {
        var e = Assert.Throws<ToolError>(() => new ElementRegistry().Get(42));
        Assert.Equal(ErrorCodes.UnknownId, e.Code);
        Assert.Contains("snapshot", e.Message);
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("[12]", 12)]
    [InlineData(" e7 ", 7)]
    [InlineData("#3", 3)]
    public void ParseId_accepts_common_forms(string s, int expected) => Assert.Equal(expected, ElementRegistry.ParseId(s));

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("button")]
    [InlineData("-4")]
    public void ParseId_rejects_garbage(string s) => Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<ToolError>(() => ElementRegistry.ParseId(s)).Code);

    [Fact]
    public void Least_recently_used_ids_are_evicted_over_capacity()
    {
        var reg = new ElementRegistry(capacity: 10);
        var first = reg.Register(Button("first"), 1).Id;
        for (int i = 0; i < 9; i++) reg.Register(Button("b" + i), 1);
        var keep = reg.Register(Button("x"), 1); // 11th: triggers eviction of the oldest
        Assert.False(reg.TryGet(first, out _));
        Assert.True(reg.TryGet(keep.Id, out _));
        Assert.True(reg.Count <= 10);
    }

    [Fact]
    public void Evicted_ids_are_never_reused_for_other_elements()
    {
        var reg = new ElementRegistry(capacity: 5);
        var ids = new HashSet<int>();
        for (int i = 0; i < 50; i++) Assert.True(ids.Add(reg.Register(Button("b" + i), 1).Id));
    }
}
