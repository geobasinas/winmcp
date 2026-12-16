namespace WinMcp.Automation;

/// <summary>Rectangle in physical screen pixels (the single coordinate space used everywhere).</summary>
public readonly record struct Box(int X, int Y, int W, int H)
{
    public static readonly Box Empty = new(0, 0, 0, 0);
    public bool IsEmpty => W <= 0 || H <= 0;
    public int Right => X + W;
    public int Bottom => Y + H;
    public int CenterX => X + W / 2;
    public int CenterY => Y + H / 2;
    public long Area => IsEmpty ? 0 : (long)W * H;
    public bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;
    public bool Intersects(Box o) => !IsEmpty && !o.IsEmpty && X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
    public Box Intersect(Box o)
    {
        int l = Math.Max(X, o.X), t = Math.Max(Y, o.Y), r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
        return r > l && b > t ? new Box(l, t, r - l, b - t) : Empty;
    }
    public static Box FromLTRB(int l, int t, int r, int b) => new(l, t, r - l, b - t);
    public static Box FromDoubles(double[]? a)
    {
        if (a == null || a.Length < 4 || double.IsInfinity(a[0]) || double.IsNaN(a[0])) return Empty;
        return new Box((int)Math.Round(a[0]), (int)Math.Round(a[1]), (int)Math.Round(a[2]), (int)Math.Round(a[3]));
    }
    public override string ToString() => $"{X},{Y},{W},{H}";
}
