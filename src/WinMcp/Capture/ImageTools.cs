using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using WinMcp.Automation;

namespace WinMcp.Capture;

public static class ImageTools
{
    /// <summary>Downscales so the longest side is at most <paramref name="maxSide"/>. Returns the scale (image px per screen px).</summary>
    public static Bitmap Fit(Bitmap src, int maxSide, out double scale)
    {
        int longest = Math.Max(src.Width, src.Height);
        if (maxSide <= 0 || longest <= maxSide) { scale = 1; return src; }
        scale = (double)maxSide / longest;
        int w = Math.Max(1, (int)Math.Round(src.Width * scale)), h = Math.Max(1, (int)Math.Round(src.Height * scale));
        var dst = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.DrawImage(src, new Rectangle(0, 0, w, h));
        return dst;
    }

    public static byte[] Encode(Bitmap bmp, string format, int quality, out string mime)
    {
        using var ms = new MemoryStream();
        if (format.Equals("png", StringComparison.OrdinalIgnoreCase))
        {
            bmp.Save(ms, ImageFormat.Png);
            mime = "image/png";
        }
        else
        {
            var enc = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
            using var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 30, 100));
            bmp.Save(ms, enc, ps);
            mime = "image/jpeg";
        }
        return ms.ToArray();
    }

    private static readonly Color[] Palette =
    {
        Color.FromArgb(230, 25, 75), Color.FromArgb(0, 130, 200), Color.FromArgb(60, 180, 75), Color.FromArgb(245, 130, 48),
        Color.FromArgb(145, 30, 180), Color.FromArgb(0, 128, 128), Color.FromArgb(170, 110, 40), Color.FromArgb(128, 0, 0),
    };

    /// <summary>Draws numbered boxes (element ids) on an already-scaled image. Boxes are in screen pixels.</summary>
    public static void DrawMarks(Bitmap img, IEnumerable<(int Id, Box B)> marks, Box area, double scale)
    {
        using var g = Graphics.FromImage(img);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
        var placed = new List<RectangleF>();
        foreach (var (id, b) in marks)
        {
            var c = Palette[id % Palette.Length];
            var r = new RectangleF((float)((b.X - area.X) * scale), (float)((b.Y - area.Y) * scale), (float)(b.W * scale), (float)(b.H * scale));
            if (r.Width < 2 || r.Height < 2) continue;
            using (var pen = new Pen(c, 1.5f)) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            var label = id.ToString();
            var sz = g.MeasureString(label, font);
            var lr = new RectangleF(r.X, r.Y - sz.Height + 1, sz.Width + 2, sz.Height - 1);
            if (lr.Y < 0) lr.Y = r.Y;
            if (placed.Any(p => p.IntersectsWith(lr))) lr.Y = r.Bottom - lr.Height;
            placed.Add(lr);
            using (var bg = new SolidBrush(c)) g.FillRectangle(bg, lr);
            g.DrawString(label, font, Brushes.White, lr.X + 1, lr.Y - 1);
        }
    }

    public static byte[] ToBgra(Bitmap bmp, out int w, out int h)
    {
        w = bmp.Width; h = bmp.Height;
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var buf = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                System.Runtime.InteropServices.Marshal.Copy(bd.Scan0 + y * bd.Stride, buf, y * w * 4, w * 4);
            for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;
            return buf;
        }
        finally { bmp.UnlockBits(bd); }
    }
}
