using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace MyPWAs;

static class Icons
{
    static readonly int[] Sizes = [16, 20, 24, 32, 48, 64, 256];

    /// <summary>Saves the picture as id.ico (windows, tray, shortcuts) and id.png (notifications).</summary>
    public static void Save(PwaConfig app, Bitmap source) => File.WriteAllBytes(Path.ChangeExtension(app.IconPath, ".png"), SaveIco(app.IconPath, source));

    /// <summary>Saves the picture in every size Windows uses. Returns the largest, as PNG.</summary>
    public static byte[] SaveIco(string path, Bitmap source)
    {
        var frames = Sizes.Select(s => { using var b = Resize(source, s); return Png(b); }).ToArray();
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)frames.Length);
            var offset = 6 + 16 * frames.Length;
            for (var i = 0; i < frames.Length; i++)
            {
                var size = (byte)(Sizes[i] == 256 ? 0 : Sizes[i]);
                w.Write(size); w.Write(size); w.Write((short)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var f in frames) w.Write(f);
        }
        return frames[^1];
    }

    public static Bitmap Letter(string name)
    {
        var bmp = new Bitmap(256, 256);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var back = new SolidBrush(Color.FromArgb(0x2B, 0x5D, 0x8A));
        using var path = new GraphicsPath();
        path.AddArc(0, 0, 90, 90, 180, 90); path.AddArc(165, 0, 90, 90, 270, 90);
        path.AddArc(165, 165, 90, 90, 0, 90); path.AddArc(0, 165, 90, 90, 90, 90);
        path.CloseFigure();
        g.FillPath(back, path);
        Centre(g, name.Length > 0 ? name[..1].ToUpperInvariant() : "?", 150, 256);
        return bmp;
    }

    /// <summary>The icon's main colour, at the same depth the manager uses: hues vote by how vivid each pixel is.</summary>
    public static Color Colour(PwaConfig app)
    {
        using var icon = new Icon(app.IconPath, 48, 48);
        using var bmp = icon.ToBitmap();
        var bins = new (double Weight, double A, double B)[24];
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
            {
                var p = bmp.GetPixel(x, y);
                if (p.A < 128) continue;
                double r = Linear(p.R), gr = Linear(p.G), b = Linear(p.B);
                var l = Math.Cbrt(.4122214708 * r + .5363325363 * gr + .0514459929 * b);
                var m = Math.Cbrt(.2119034982 * r + .6806995451 * gr + .1073969566 * b);
                var s = Math.Cbrt(.0883024619 * r + .2817188376 * gr + .6299787005 * b);
                double A = 1.9779984951 * l - 2.428592205 * m + .4505937099 * s, B = .0259040371 * l + .7827717662 * m - .808675766 * s;
                var c = Math.Sqrt(A * A + B * B);
                if (c < .03) continue;
                ref var bin = ref bins[(int)((Math.Atan2(B, A) / Math.PI + 1) / 2 * 24) % 24];
                bin.Weight += c; bin.A += A; bin.B += B;
            }
        var best = bins.MaxBy(b => b.Weight);
        return best.Weight > 1.5 ? Oklch(.40, .105, Math.Atan2(best.B, best.A)) : Oklch(.40, .03, 255 * Math.PI / 180);

        static double Linear(byte v) { var c = v / 255.0; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
    }

    static Color Oklch(double L, double c, double h)
    {
        double a = c * Math.Cos(h), b = c * Math.Sin(h);
        double l = Math.Pow(L + .3963377774 * a + .2158037573 * b, 3), m = Math.Pow(L - .1055613458 * a - .0638541728 * b, 3), s = Math.Pow(L - .0894841775 * a - 1.291485548 * b, 3);
        return Color.FromArgb(Channel(4.0767416621 * l - 3.3077115913 * m + .2309699292 * s), Channel(-1.2684380046 * l + 2.6097574011 * m - .3413193965 * s), Channel(-.0041960863 * l - .7034186147 * m + 1.707614701 * s));

        static int Channel(double v) { v = Math.Clamp(v, 0, 1); return (int)Math.Round(255 * (v <= .0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - .055)); }
    }

    /// <summary>The app's icon at tray size, with a red dot or count when there is something unread.</summary>
    public static Icon Tray(PwaConfig app, int badge)
    {
        var size = SystemInformation.SmallIconSize.Width;
        if (badge == 0) return new Icon(app.IconPath, size, size);
        using var icon = new Icon(app.IconPath, 32, 32);
        using var bmp = Resize(icon.ToBitmap(), 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.White, 11, 11, 21, 21);
            g.FillEllipse(Brushes.Firebrick, 13, 13, 18, 18);
        }
        return ToIcon(bmp);
    }

    /// <summary>Badge laid over the taskbar button.</summary>
    public static Icon Overlay(int badge)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.Firebrick, 0, 0, 31, 31);
            if (badge > 0) Centre(g, badge > 99 ? "99" : badge.ToString(), badge > 9 ? 17 : 21, 32);
        }
        return ToIcon(bmp);
    }

    /// <summary>One of Windows' own symbols, at small icon size.</summary>
    public static Icon Glyph(string glyph, Color colour)
    {
        var size = Math.Max(SystemInformation.SmallIconSize.Width, 32);
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Segoe Fluent Icons", size * .8f, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(colour))
        using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.DrawString(glyph, font, brush, new RectangleF(-size, 0, size * 3, size), format);
        }
        return ToIcon(bmp);
    }

    static void Centre(Graphics g, string text, float px, int box)
    {
        using var font = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.DrawString(text, font, Brushes.White, new RectangleF(-box, 0, box * 3, box), format);
    }

    static Icon ToIcon(Bitmap bmp)
    {
        var handle = bmp.GetHicon();
        try { using var borrowed = Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { Shell.DestroyIcon(handle); }
    }

    static Bitmap Resize(Image source, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var scale = Math.Min((float)size / source.Width, (float)size / source.Height);
        float w = source.Width * scale, h = source.Height * scale;
        g.DrawImage(source, (size - w) / 2, (size - h) / 2, w, h);
        return bmp;
    }

    static byte[] Png(Bitmap b) { using var ms = new MemoryStream(); b.Save(ms, ImageFormat.Png); return ms.ToArray(); }
}
