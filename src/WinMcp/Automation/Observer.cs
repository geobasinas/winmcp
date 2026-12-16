using System.Text;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>
/// Captures cheap "before" state ahead of an action and reports what changed afterwards: new/closed windows
/// (dialogs, menus, popups), the foreground change, and a diff of the acted-on window.
/// </summary>
public sealed class Observer
{
    private readonly HashSet<IntPtr> _before;
    private readonly IntPtr _fgBefore;
    private readonly IntPtr _top;

    private Observer(IntPtr top)
    {
        _top = top;
        _before = VisibleTopLevel();
        _fgBefore = Win32.RootOf(Win32.GetForegroundWindow());
    }

    public static Observer Begin(IntPtr top) => new(top);

    public static HashSet<IntPtr> VisibleTopLevel()
    {
        var set = new HashSet<IntPtr>();
        Win32.EnumWindows((h, _) =>
        {
            if (Win32.IsWindowVisible(h) && !Win32.IsCloaked(h)) set.Add(h);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    private static bool Interesting(IntPtr h)
    {
        var cls = Win32.GetClassNameOf(h);
        if (cls is "WinMcpOverlay" or "WinMcpMsg" or "tooltips_class32" or "SysShadow" or "IME" or "MSCTFIME UI" or "Shell_TrayWnd") return false;
        Win32.GetWindowRect(h, out var r);
        return r.Right - r.Left > 4 && r.Bottom - r.Top > 4;
    }

    /// <summary>Runs on the UIA thread after the action. Returns "" when nothing worth reporting changed.</summary>
    public string End(int settleMs = 200, int maxDiffLines = 20, int popupNodes = 60)
    {
        Thread.Sleep(settleMs);
        var sb = new StringBuilder();
        var after = VisibleTopLevel();
        var opened = after.Where(h => !_before.Contains(h) && Interesting(h)).ToList();
        var closed = _before.Where(h => !after.Contains(h) && Interesting(h) && !Win32.IsWindow(h) | !Win32.IsWindowVisible(h)).ToList();
        if (opened.Count == 0 && after.Count != _before.Count)
        {
            // Popups can take a moment longer to show.
            Thread.Sleep(150);
            after = VisibleTopLevel();
            opened = after.Where(h => !_before.Contains(h) && Interesting(h)).ToList();
        }
        var fg = Win32.RootOf(Win32.GetForegroundWindow());

        foreach (var h in opened.Take(3))
        {
            try
            {
                var raw = Snapshotter.Instance.FetchWindow(h, null, 3000);
                var c = TreeCompactor.Compact(raw, new CompactOptions { MaxNodes = popupNodes, Clip = Displays.VirtualScreen() });
                Snapshotter.Instance.AssignIds(c, h);
                var title = Win32.GetWindowTitle(h);
                sb.Append("opened ").Append(Roles.Of(raw)).Append(' ').Append(title.Length > 0 ? Text.Quote(Text.Truncate(title, 60)) : "")
                  .Append(' ').Append(Win32.Hex(h)).Append(":\n").Append(TreeFormatter.Render(c));
            }
            catch (Exception e) { sb.Append("opened window ").Append(Win32.Hex(h)).Append(" (unreadable: ").Append(e.Message).Append(")\n"); }
        }
        if (opened.Count > 3) sb.Append($"(+{opened.Count - 3} more new windows)\n");
        foreach (var h in closed.Take(3))
            sb.Append("closed window ").Append(Win32.Hex(h)).Append('\n');
        if (fg != _fgBefore && !opened.Contains(fg) && fg != IntPtr.Zero)
            sb.Append("foreground is now ").Append(WindowFinder.Info(fg).Short()).Append('\n');

        if (_top != IntPtr.Zero && Win32.IsWindow(_top) && Win32.IsWindowVisible(_top) && !opened.Contains(_top))
        {
            if (Snapshotter.Instance.HasBaseline(_top))
            {
                var o = Snapshotter.Instance.Observe(_top, Snapshotter.Instance.DefaultMaxNodes);
                if (o is { } r && !r.Diff.IsEmpty)
                {
                    sb.Append($"window changes: +{r.Diff.Added} -{r.Diff.Removed} ~{r.Diff.Changed}\n");
                    foreach (var l in r.Diff.Lines.Take(maxDiffLines)) sb.Append(l).Append('\n');
                    if (r.Diff.Lines.Count > maxDiffLines || r.Diff.Overflow) sb.Append("… more changes; take a snapshot for the full tree\n");
                }
                else if (o != null) sb.Append("no visible change in the window\n");
            }
        }
        else if (_top != IntPtr.Zero && !Win32.IsWindow(_top)) sb.Append("the window closed\n");
        return sb.ToString().TrimEnd();
    }
}
