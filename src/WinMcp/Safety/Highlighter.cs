using System.Runtime.InteropServices;
using WinMcp.Automation;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Safety;

/// <summary>Draws a brief coloured frame around the element or point being acted on. Click-through and excluded from screenshots.</summary>
public static class Highlighter
{
    public static bool Enabled { get; set; } = true;
    public static int DurationMs { get; set; } = 700;

    private static IntPtr _hwnd;
    private static WndProc? _proc;
    private static IntPtr _brush;
    private const int TimerId = 77;
    private const int Thickness = 3;

    public static void Flash(Box b, bool isPoint = false)
    {
        if (!Enabled || b.IsEmpty && !isPoint) return;
        if (isPoint) b = new Box(b.X - 14, b.Y - 14, 28, 28);
        MessageThread.Instance.Post(() => Show(b));
    }

    public static void FlashPoint(int x, int y) => Flash(new Box(x, y, 0, 0), true);

    private static void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero) return;
        _proc = Proc;
        _brush = Win32.CreateSolidBrush(0x0000A5FF); // BGR: orange
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = Win32.GetModuleHandle(null), lpszClassName = "WinMcpOverlay", hbrBackground = _brush,
        };
        Win32.RegisterClassEx(ref wc);
        int ex = (int)(Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST | Win32.WS_EX_NOACTIVATE);
        _hwnd = Win32.CreateWindowEx(ex, "WinMcpOverlay", "", unchecked((int)0x80000000) /* WS_POPUP */, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        Win32.SetLayeredWindowAttributes(_hwnd, 0, 230, Win32.LWA_ALPHA);
        Win32.SetWindowDisplayAffinity(_hwnd, Win32.WDA_EXCLUDEFROMCAPTURE);
    }

    private static void Show(Box b)
    {
        try
        {
            EnsureWindow();
            int pad = Thickness + 1;
            int x = b.X - pad, y = b.Y - pad, w = b.W + 2 * pad, h = b.H + 2 * pad;
            var outer = Win32.CreateRectRgn(0, 0, w, h);
            var inner = Win32.CreateRectRgn(Thickness, Thickness, w - Thickness, h - Thickness);
            Win32.CombineRgn(outer, outer, inner, Win32.RGN_DIFF);
            Win32.DeleteObject(inner);
            Win32.SetWindowRgn(_hwnd, outer, false); // system owns the region now
            Win32.SetWindowPos(_hwnd, new IntPtr(-1), x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            Win32.InvalidateRect(_hwnd, IntPtr.Zero, true);
            Win32.SetTimer(_hwnd, new IntPtr(TimerId), (uint)DurationMs, IntPtr.Zero);
        }
        catch (Exception e) { Log.Debug("highlight failed: " + e.Message); }
    }

    private static IntPtr Proc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == Win32.WM_TIMER && w.ToInt64() == TimerId)
        {
            Win32.KillTimer(hwnd, new IntPtr(TimerId));
            Win32.ShowWindow(hwnd, Win32.SW_HIDE);
            return IntPtr.Zero;
        }
        if (msg == Win32.WM_NCHITTEST) return new IntPtr(-1); // HTTRANSPARENT
        return Win32.DefWindowProc(hwnd, msg, w, l);
    }
}
