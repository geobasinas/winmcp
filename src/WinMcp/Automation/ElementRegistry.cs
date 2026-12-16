using WinMcp.Util;

namespace WinMcp.Automation;

public sealed class ElementRecord
{
    public int Id { get; init; }
    public string? Key { get; set; }
    public object? Native { get; set; }
    public int ControlType { get; set; }
    public string Name { get; set; } = "";
    public string? AutomationId { get; set; }
    public string? ClassName { get; set; }
    public Box Bounds { get; set; }
    public IntPtr TopHwnd { get; set; }
    public long LastUsed { get; set; }
    public string Describe() => $"[{Id}] {Roles.Of(ControlType)}{(Name.Length > 0 ? " " + Text.Quote(Text.Truncate(Name, 60)) : "")}";
}

/// <summary>
/// Maps short numeric ids to elements. Ids are never reused for a different element: the same backend
/// element (same runtime id and control type) keeps its id across snapshots, everything else gets a new number.
/// </summary>
public sealed class ElementRegistry
{
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ElementRecord> _byId = new();
    private int _next;
    private long _clock;

    public int Capacity { get; }
    public ElementRegistry(int capacity = 20000) { Capacity = capacity; }
    public int Count { get { lock (_lock) return _byId.Count; } }

    public ElementRecord Register(RawNode n, IntPtr topHwnd, string? displayName = null)
    {
        lock (_lock)
        {
            long now = ++_clock;
            string name = displayName ?? Text.Clean(n.Name);
            if (n.Key != null && _byKey.TryGetValue(n.Key, out var existingId) && _byId.TryGetValue(existingId, out var rec)
                && rec.ControlType == n.ControlType && rec.Name == name)
            {
                rec.Native = n.Native ?? rec.Native;
                rec.Name = name;
                rec.Bounds = n.Bounds;
                rec.AutomationId = n.AutomationId;
                rec.TopHwnd = topHwnd;
                rec.LastUsed = now;
                return rec;
            }
            var r = new ElementRecord
            {
                Id = ++_next, Key = n.Key, Native = n.Native, ControlType = n.ControlType, Name = name,
                AutomationId = n.AutomationId, ClassName = n.ClassName, Bounds = n.Bounds, TopHwnd = topHwnd, LastUsed = now,
            };
            _byId[r.Id] = r;
            if (n.Key != null) _byKey[n.Key] = r.Id;
            if (_byId.Count > Capacity) Evict();
            return r;
        }
    }

    public ElementRecord Get(int id)
    {
        lock (_lock)
        {
            if (_byId.TryGetValue(id, out var r)) { r.LastUsed = ++_clock; return r; }
        }
        throw new ToolError(ErrorCodes.UnknownId, $"Element id {id} is unknown or expired. Take a new snapshot and use the ids from it.");
    }

    public bool TryGet(int id, out ElementRecord? rec)
    {
        lock (_lock) return _byId.TryGetValue(id, out rec);
    }

    /// <summary>Points an existing id at a re-resolved element (same role and name, new backend identity).</summary>
    public void Rebind(ElementRecord rec, string? newKey, object native, Box bounds)
    {
        lock (_lock)
        {
            if (rec.Key != null && _byKey.TryGetValue(rec.Key, out var id) && id == rec.Id) _byKey.Remove(rec.Key);
            rec.Key = newKey;
            rec.Native = native;
            rec.Bounds = bounds;
            if (newKey != null) _byKey[newKey] = rec.Id;
        }
    }

    public static int ParseId(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) throw new ToolError(ErrorCodes.InvalidArgument, "Missing element id.");
        var t = s.Trim().Trim('[', ']', '#').TrimStart('e', 'E');
        if (int.TryParse(t, out int id) && id > 0) return id;
        throw new ToolError(ErrorCodes.InvalidArgument, $"'{s}' is not an element id. Use the number shown in brackets in a snapshot, e.g. \"12\".");
    }

    private void Evict()
    {
        int remove = Math.Max(1, Capacity / 10);
        foreach (var r in _byId.Values.OrderBy(r => r.LastUsed).Take(remove).ToList())
        {
            _byId.Remove(r.Id);
            if (r.Key != null && _byKey.TryGetValue(r.Key, out var id) && id == r.Id) _byKey.Remove(r.Key);
        }
    }
}
