using System.Collections.Concurrent;
using System.Diagnostics;
using WinMcp.Util;

namespace WinMcp.Automation;

/// <summary>
/// Runs all UI Automation calls on one dedicated MTA thread. If a call hangs (e.g. the target app is frozen),
/// a watchdog abandons that thread and starts a fresh one so the server keeps responding.
/// </summary>
public sealed class UiaThread : IDisposable
{
    private sealed class Worker
    {
        public readonly BlockingCollection<Action> Queue = new();
        public long BusySinceTicks;
        public volatile bool Abandoned;
        public Thread? Thread;
    }

    private readonly object _lock = new();
    private Worker _worker;
    private readonly Timer _watchdog;
    private int _generation;

    public TimeSpan HangLimit { get; set; } = TimeSpan.FromSeconds(25);
    public static UiaThread Instance { get; } = new();

    private UiaThread()
    {
        _worker = Start();
        _watchdog = new Timer(_ => CheckHang(), null, 1000, 1000);
    }

    public bool IsCurrentThread => Thread.CurrentThread == _worker.Thread;

    public Task<T> Run<T>(Func<T> fn, int timeoutMs = 20000, CancellationToken ct = default)
    {
        if (IsCurrentThread) return Task.FromResult(fn());
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action job = () =>
        {
            if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return; }
            try { tcs.TrySetResult(fn()); }
            catch (Exception e) { tcs.TrySetException(e); }
        };
        lock (_lock) _worker.Queue.Add(job);
        return Wrap(tcs.Task, timeoutMs, ct);
    }

    public Task Run(Action fn, int timeoutMs = 20000, CancellationToken ct = default) => Run(() => { fn(); return true; }, timeoutMs, ct);

    private static async Task<T> Wrap<T>(Task<T> t, int timeoutMs, CancellationToken ct)
    {
        try { return await t.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            throw new ToolError(ErrorCodes.Timeout, $"UI Automation did not answer within {timeoutMs / 1000.0:0.#}s; the target application may be busy or hung.");
        }
    }

    private Worker Start()
    {
        var w = new Worker();
        int gen = Interlocked.Increment(ref _generation);
        var t = new Thread(() => Loop(w)) { IsBackground = true, Name = $"UIA-{gen}" };
        t.SetApartmentState(ApartmentState.MTA);
        w.Thread = t;
        t.Start();
        return w;
    }

    private void Loop(Worker w)
    {
        foreach (var job in w.Queue.GetConsumingEnumerable())
        {
            Interlocked.Exchange(ref w.BusySinceTicks, Stopwatch.GetTimestamp());
            try { job(); } catch { /* jobs capture their own exceptions */ }
            Interlocked.Exchange(ref w.BusySinceTicks, 0);
            if (w.Abandoned)
            {
                // Hand any remaining work to the current worker and exit.
                lock (_lock) { while (w.Queue.TryTake(out var rest)) _worker.Queue.Add(rest); }
                return;
            }
        }
    }

    private void CheckHang()
    {
        var w = _worker;
        long since = Interlocked.Read(ref w.BusySinceTicks);
        if (since == 0) return;
        if (Stopwatch.GetElapsedTime(since) < HangLimit) return;
        lock (_lock)
        {
            if (!ReferenceEquals(w, _worker)) return;
            w.Abandoned = true;
            var fresh = Start();
            while (w.Queue.TryTake(out var job)) fresh.Queue.Add(job);
            _worker = fresh;
            Log.Warn($"UIA thread hung for more than {HangLimit.TotalSeconds}s; started a new one.");
        }
    }

    public void Dispose() => _watchdog.Dispose();
}
