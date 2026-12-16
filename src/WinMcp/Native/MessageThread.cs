using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using WinMcp.Util;

namespace WinMcp.Native;

/// <summary>An STA thread with a Win32 message loop: owns the global hotkey and the highlight overlay window.</summary>
public sealed class MessageThread
{
    public static MessageThread Instance { get; } = new();

    private readonly ConcurrentQueue<Action> _work = new();
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _thread;
    private IntPtr _hwnd;
    private WndProc? _proc;
    private uint _threadId;
    private const uint WM_RUN = Win32.WM_APP + 1;
    public event Action<int>? Hotkey;
    public event Action<IntPtr, uint, IntPtr>? WndMessage;
    public IntPtr Hwnd => _hwnd;

    public void Start()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "WinMcp-Messages" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(5000);
    }

    public void Post(Action a)
    {
        Start();
        _work.Enqueue(a);
        Win32.PostMessage(_hwnd, WM_RUN, IntPtr.Zero, IntPtr.Zero);
    }

    public Task<T> Invoke<T>(Func<T> fn)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => { try { tcs.SetResult(fn()); } catch (Exception e) { tcs.SetException(e); } });
        return tcs.Task;
    }

    public Task<T> InvokeAsync<T>(Func<Task<T>> fn) => Invoke(fn).Unwrap();

    private void Loop()
    {
        _threadId = Win32.GetCurrentThreadId();
        _proc = WindowProc;
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = Win32.GetModuleHandle(null), lpszClassName = "WinMcpMsg",
        };
        Win32.RegisterClassEx(ref wc);
        _hwnd = Win32.CreateWindowEx(0, "WinMcpMsg", "WinMcp", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        _ready.Set();
        while (Win32.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Win32.TranslateMessage(ref msg);
            Win32.DispatchMessage(ref msg);
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            if (msg == WM_RUN)
            {
                while (_work.TryDequeue(out var a)) { try { a(); } catch (Exception e) { Log.Error("message thread job failed", e); } }
                return IntPtr.Zero;
            }
            if (msg == Win32.WM_HOTKEY) { Hotkey?.Invoke(w.ToInt32()); return IntPtr.Zero; }
            WndMessage?.Invoke(hwnd, msg, w);
        }
        catch (Exception e) { Log.Error("wndproc", e); }
        return Win32.DefWindowProc(hwnd, msg, w, l);
    }
}
