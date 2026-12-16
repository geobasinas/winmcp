using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>Event-driven waits built on UIA events: handlers only signal; conditions are re-checked on the UIA thread.</summary>
public static class Waiter
{
    [ComVisible(true)]
    private sealed class Handler : IUIAutomationEventHandler, IUIAutomationStructureChangedEventHandler, IUIAutomationPropertyChangedEventHandler
    {
        private readonly SemaphoreSlim _signal;
        public long LastEvent = Environment.TickCount64;
        public int Count;
        public Handler(SemaphoreSlim s) { _signal = s; }
        private void Hit() { LastEvent = Environment.TickCount64; Interlocked.Increment(ref Count); if (_signal.CurrentCount == 0) _signal.Release(); }
        public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) => Hit();
        public void HandleStructureChangedEvent(IUIAutomationElement sender, StructureChangeType changeType, int[] runtimeId) => Hit();
        public void HandlePropertyChangedEvent(IUIAutomationElement sender, int propertyId, object newValue) => Hit();
    }

    /// <summary>
    /// Waits until <paramref name="check"/> returns a non-null message, re-evaluating it whenever a UIA event fires
    /// in <paramref name="scopeHwnd"/> (or on the desktop for window open/close), with a slow safety re-check.
    /// </summary>
    public static async Task<(bool Ok, string Message, double Ms)> UntilAsync(IntPtr scopeHwnd, bool windows, Func<string?> check, int timeoutMs,
        CancellationToken ct, int[]? properties = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var signal = new SemaphoreSlim(0);
        var h = new Handler(signal);
        IUIAutomationElement? scope = null;
        await UiaThread.Instance.Run(() =>
        {
            var a = Uia.A;
            scope = scopeHwnd == IntPtr.Zero ? a.GetRootElement() : Uia.FromHandle(scopeHwnd);
            if (windows || scopeHwnd == IntPtr.Zero)
            {
                var root = a.GetRootElement();
                a.AddAutomationEventHandler(EventIds.WindowOpened, root, TreeScope.TreeScope_Subtree, null, h);
                a.AddStructureChangedEventHandler(root, TreeScope.TreeScope_Children, null, h);
            }
            if (scopeHwnd != IntPtr.Zero)
            {
                a.AddStructureChangedEventHandler(scope, TreeScope.TreeScope_Subtree, null, h);
                a.AddAutomationEventHandler(EventIds.WindowClosed, scope, TreeScope.TreeScope_Subtree, null, h);
                a.AddPropertyChangedEventHandler(scope, TreeScope.TreeScope_Subtree, null, h,
                    properties ?? new[] { P.Name, P.ValueValue, P.IsEnabled, P.IsOffscreen, P.ToggleState, P.ExpandCollapseState, P.SelectionItemIsSelected });
            }
        }, 10000, ct);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var msg = await UiaThread.Instance.Run(check, 10000, ct);
                if (msg != null) return (true, msg, sw.Elapsed.TotalMilliseconds);
                var left = timeoutMs - (int)sw.ElapsedMilliseconds;
                if (left <= 0) return (false, "", sw.Elapsed.TotalMilliseconds);
                await signal.WaitAsync(Math.Min(left, 700), ct);
                await Task.Delay(40, ct); // coalesce bursts
            }
        }
        finally
        {
            _ = UiaThread.Instance.Run(() => { try { Uia.A.RemoveAllEventHandlers(); } catch { } }, 10000);
        }
    }

    /// <summary>Waits until no UIA structure/property events have fired in the window for <paramref name="quietMs"/>.</summary>
    public static async Task<(bool Ok, double Ms, int Events)> StableAsync(IntPtr hwnd, int quietMs, int timeoutMs, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var signal = new SemaphoreSlim(0);
        var h = new Handler(signal);
        await UiaThread.Instance.Run(() =>
        {
            var a = Uia.A;
            var scope = Uia.FromHandle(hwnd);
            a.AddStructureChangedEventHandler(scope, TreeScope.TreeScope_Subtree, null, h);
            a.AddPropertyChangedEventHandler(scope, TreeScope.TreeScope_Subtree, null, h, new[] { P.Name, P.ValueValue, P.BoundingRectangle, P.IsOffscreen });
            a.AddAutomationEventHandler(EventIds.WindowOpened, a.GetRootElement(), TreeScope.TreeScope_Children, null, h);
        }, 10000, ct);
        h.LastEvent = Environment.TickCount64;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var quiet = Environment.TickCount64 - h.LastEvent;
                if (quiet >= quietMs) return (true, sw.Elapsed.TotalMilliseconds, h.Count);
                if (sw.ElapsedMilliseconds >= timeoutMs) return (false, sw.Elapsed.TotalMilliseconds, h.Count);
                await Task.Delay((int)Math.Max(20, Math.Min(quietMs - quiet, 100)), ct);
            }
        }
        finally
        {
            _ = UiaThread.Instance.Run(() => { try { Uia.A.RemoveAllEventHandlers(); } catch { } }, 10000);
        }
    }

    /// <summary>Finds the first element matching name/role (case-insensitive substring on name) under a window. UIA thread.</summary>
    public static IUIAutomationElement? Find(IntPtr hwnd, string? name, string? role, string? automationId)
    {
        var a = Uia.A;
        var root = Uia.FromHandle(hwnd);
        IUIAutomationCondition cond = a.ControlViewCondition;
        if (!string.IsNullOrEmpty(automationId)) cond = a.CreateAndCondition(cond, a.CreatePropertyCondition(P.AutomationId, automationId));
        if (!string.IsNullOrEmpty(role) && Roles.TryParse(role, out var ctId)) cond = a.CreateAndCondition(cond, a.CreatePropertyCondition(P.ControlType, ctId));
        if (string.IsNullOrEmpty(name)) return root.FindFirst(TreeScope.TreeScope_Descendants, cond);
        if (a is IUIAutomation3 && !name.Contains('*'))
        {
            try
            {
                var nc = ((IUIAutomation3)a).CreatePropertyConditionEx(P.Name, name, PropertyConditionFlags.PropertyConditionFlags_IgnoreCase | PropertyConditionFlags.PropertyConditionFlags_MatchSubstring);
                return root.FindFirst(TreeScope.TreeScope_Descendants, a.CreateAndCondition(cond, nc));
            }
            catch { }
        }
        var all = root.FindAll(TreeScope.TreeScope_Descendants, cond);
        var folded = Text.Fold(name.Replace("*", ""));
        for (int i = 0; i < all.Length; i++)
        {
            var e = all.GetElement(i);
            if (Text.Fold(e.CurrentName).Contains(folded)) return e;
        }
        return null;
    }
}
