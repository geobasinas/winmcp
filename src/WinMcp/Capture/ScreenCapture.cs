using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinMcp.Automation;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Capture;

/// <summary>
/// Screen capture in physical pixels. DXGI Desktop Duplication per output (kept open, so repeated captures cost a
/// frame copy), with a GDI BitBlt fallback (e.g. no duplication support in this session) and PrintWindow for
/// covered windows.
/// </summary>
public static class ScreenCapture
{
    private sealed class OutputDup : IDisposable
    {
        public required Box Bounds;
        public required ID3D11Device Device;
        public required ID3D11DeviceContext Ctx;
        public required IDXGIOutputDuplication Dup;
        public ID3D11Texture2D? Staging;
        public byte[]? Last;
        public int W, H;
        public void Dispose()
        {
            try { Staging?.Dispose(); Dup.Dispose(); Ctx.Dispose(); Device.Dispose(); } catch { }
        }
    }

    private static readonly object Lock = new();
    private static List<OutputDup>? _outputs;
    private static bool _dxgiBroken;
    public static string LastMethod { get; private set; } = "";

    /// <summary>Captures a rectangle of the virtual screen.</summary>
    public static Bitmap CaptureArea(Box area)
    {
        var vs = Displays.VirtualScreen();
        area = area.Intersect(vs);
        if (area.IsEmpty) throw new ToolError(ErrorCodes.InvalidArgument, "The capture area is outside every monitor.");
        lock (Lock)
        {
            if (!_dxgiBroken)
            {
                try
                {
                    var bmp = CaptureDxgi(area);
                    if (bmp != null) { LastMethod = "DXGI Desktop Duplication"; return bmp; }
                }
                catch (Exception e)
                {
                    Log.Warn("DXGI capture failed, falling back to GDI: " + e.Message);
                    Reset();
                }
            }
        }
        LastMethod = "GDI";
        return CaptureGdi(area);
    }

    /// <summary>Captures a window: the screen area when it is visible on top, otherwise PrintWindow.</summary>
    public static Bitmap CaptureWindow(IntPtr hwnd, out Box area, out string method)
    {
        var info = WindowFinder.Info(hwnd);
        area = info.Bounds;
        if (info.Minimized) throw new ToolError(ErrorCodes.InvalidArgument, $"Window {info.Short()} is minimized; restore it first.");
        if (IsMostlyVisible(hwnd, area))
        {
            var b = CaptureArea(area);
            area = area.Intersect(Displays.VirtualScreen());
            method = LastMethod;
            return b;
        }
        method = "PrintWindow (window is covered)";
        return PrintWin(hwnd, ref area);
    }

    private static bool IsMostlyVisible(IntPtr hwnd, Box b)
    {
        int hits = 0, total = 0;
        for (int i = 1; i <= 4; i++)
            for (int j = 1; j <= 4; j++)
            {
                int x = b.X + b.W * i / 5, y = b.Y + b.H * j / 5;
                total++;
                var h = Win32.WindowFromPoint(new POINT(x, y));
                if (h != IntPtr.Zero && Win32.RootOf(h) == Win32.RootOf(hwnd)) hits++;
            }
        return hits >= total * 0.9;
    }

    private static Bitmap PrintWin(IntPtr hwnd, ref Box area)
    {
        Win32.GetWindowRect(hwnd, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) throw new ToolError(ErrorCodes.Failed, "Window has no size.");
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var hdc = g.GetHdc();
            try { Win32.PrintWindow(hwnd, hdc, Win32.PW_RENDERFULLCONTENT); }
            finally { g.ReleaseHdc(hdc); }
        }
        // Crop the invisible resize borders so the image matches the DWM frame used everywhere else.
        var crop = area.Intersect(new Box(r.Left, r.Top, w, h));
        if (crop.IsEmpty || crop.W == w && crop.H == h) { area = new Box(r.Left, r.Top, w, h); return bmp; }
        var c = bmp.Clone(new Rectangle(crop.X - r.Left, crop.Y - r.Top, crop.W, crop.H), PixelFormat.Format32bppRgb);
        bmp.Dispose();
        area = crop;
        return c;
    }

    public static Bitmap CaptureGdi(Box a)
    {
        var screen = Win32.GetDC(IntPtr.Zero);
        var mem = Win32.CreateCompatibleDC(screen);
        var hbmp = Win32.CreateCompatibleBitmap(screen, a.W, a.H);
        var old = Win32.SelectObject(mem, hbmp);
        try
        {
            Win32.BitBlt(mem, 0, 0, a.W, a.H, screen, a.X, a.Y, Win32.SRCCOPY | 0x40000000 /* CAPTUREBLT */);
            Win32.SelectObject(mem, old);
            using var tmp = Image.FromHbitmap(hbmp);
            return tmp.Clone(new Rectangle(0, 0, a.W, a.H), PixelFormat.Format32bppRgb);
        }
        finally
        {
            Win32.DeleteObject(hbmp);
            Win32.DeleteDC(mem);
            Win32.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static void Reset()
    {
        if (_outputs != null) foreach (var o in _outputs) o.Dispose();
        _outputs = null;
    }

    private static List<OutputDup> Outputs()
    {
        if (_outputs != null) return _outputs;
        var list = new List<OutputDup>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint ai = 0; factory.EnumAdapters1(ai, out IDXGIAdapter1? adapter).Success; ai++)
        {
            using (adapter)
            {
                for (uint oi = 0; adapter!.EnumOutputs(oi, out IDXGIOutput? output).Success; oi++)
                {
                    using (output)
                    {
                        var d = output!.Description;
                        if (!d.AttachedToDesktop) continue;
                        try
                        {
                            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, null!, out ID3D11Device? dev, out ID3D11DeviceContext? ctx).CheckError();
                            using var o1 = output.QueryInterface<IDXGIOutput1>();
                            var dup = o1.DuplicateOutput(dev!);
                            var rc = d.DesktopCoordinates;
                            list.Add(new OutputDup { Bounds = Box.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom), Device = dev!, Ctx = ctx!, Dup = dup });
                        }
                        catch (Exception e) { Log.Debug($"DXGI output {oi}: {e.Message}"); }
                    }
                }
            }
        }
        if (list.Count == 0) { _dxgiBroken = true; throw new InvalidOperationException("no duplicable outputs"); }
        return _outputs = list;
    }

    private static Bitmap? CaptureDxgi(Box area)
    {
        var outs = Outputs();
        var bmp = new Bitmap(area.W, area.H, PixelFormat.Format32bppRgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, area.W, area.H), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        int covered = 0;
        try
        {
            foreach (var o in outs)
            {
                var part = o.Bounds.Intersect(area);
                if (part.IsEmpty) continue;
                if (!Grab(o)) return null;
                int ox = part.X - o.Bounds.X, oy = part.Y - o.Bounds.Y;
                int dx = part.X - area.X, dy = part.Y - area.Y;
                for (int row = 0; row < part.H; row++)
                {
                    int src = ((oy + row) * o.W + ox) * 4;
                    Marshal.Copy(o.Last!, src, bd.Scan0 + (dy + row) * bd.Stride + dx * 4, part.W * 4);
                }
                covered += part.Area > int.MaxValue ? int.MaxValue : (int)part.Area;
            }
        }
        finally { bmp.UnlockBits(bd); }
        if (covered == 0) { bmp.Dispose(); return null; }
        return bmp;
    }

    /// <summary>Refreshes the output's last frame. A timeout means nothing changed since the previous frame.</summary>
    private static bool Grab(OutputDup o)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var hr = o.Dup.AcquireNextFrame(o.Last == null ? 500u : 30u, out var info, out IDXGIResource? res);
            if (hr.Code == unchecked((int)0x887A0027)) // DXGI_ERROR_WAIT_TIMEOUT
            {
                if (o.Last != null) return true;
                continue;
            }
            if (hr.Failure) { Reset(); throw new InvalidOperationException($"AcquireNextFrame 0x{hr.Code:X8}"); }
            try
            {
                if (info.LastPresentTime == 0 && o.Last != null) return true; // pointer-only update
                using var tex = res!.QueryInterface<ID3D11Texture2D>();
                var desc = tex.Description;
                if (o.Staging == null || o.W != (int)desc.Width || o.H != (int)desc.Height)
                {
                    o.Staging?.Dispose();
                    o.W = (int)desc.Width; o.H = (int)desc.Height;
                    o.Staging = o.Device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = desc.Width, Height = desc.Height, MipLevels = 1, ArraySize = 1, Format = desc.Format,
                        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging,
                        CPUAccessFlags = CpuAccessFlags.Read, BindFlags = BindFlags.None, MiscFlags = ResourceOptionFlags.None,
                    });
                    o.Last = null;
                }
                o.Ctx.CopyResource(o.Staging, tex);
                var map = o.Ctx.Map(o.Staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    var buf = o.Last ?? new byte[o.W * o.H * 4];
                    for (int y = 0; y < o.H; y++)
                        Marshal.Copy(map.DataPointer + y * (int)map.RowPitch, buf, y * o.W * 4, o.W * 4);
                    o.Last = buf;
                }
                finally { o.Ctx.Unmap(o.Staging, 0); }
                if (info.LastPresentTime == 0 && attempt == 0) continue; // first frame may be blank: try once more briefly
                return true;
            }
            finally
            {
                res?.Dispose();
                o.Dup.ReleaseFrame();
            }
        }
        return o.Last != null;
    }
}
