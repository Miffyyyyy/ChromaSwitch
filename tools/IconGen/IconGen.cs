#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property NoWarn=CA1416
// Generates src/ChromaSwitch/Assets/ChromaSwitch.ico and logo.png.
// Usage: dotnet run tools/IconGen/IconGen.cs -- <assets folder>
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);

Bitmap Render(int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.Clear(Color.Transparent);

    float s = size;
    float pad = s * 0.04f;
    var rect = new RectangleF(pad, pad, s - 2 * pad, s - 2 * pad);
    float r = s * 0.24f;
    using var path = Rounded(rect, r);
    using (var bg = new SolidBrush(Color.FromArgb(255, 46, 57, 95)))
        g.FillPath(bg, path);

    // contrast disc: ring + left half filled
    float cr = s * 0.25f;
    float cx = s / 2f, cy = s / 2f;
    float stroke = Math.Max(1.5f, s * 0.075f);
    var disc = new RectangleF(cx - cr, cy - cr, 2 * cr, 2 * cr);
    using (var fill = new SolidBrush(Color.FromArgb(255, 148, 163, 250))) g.FillPie(fill, disc.X, disc.Y, disc.Width, disc.Height, 90, 180);
    using (var pen = new Pen(Color.FromArgb(255, 148, 163, 250), stroke)) g.DrawArc(pen, disc, 28, 304);

    // small spark dot (switch indicator)
    if (size >= 32)
    {
        float d = s * 0.11f;
        using var dot = new SolidBrush(Color.FromArgb(255, 237, 157, 104));
        g.FillEllipse(dot, cx + cr - d / 2, cy - d / 2, d, d);
    }
    return bmp;
}

static GraphicsPath Rounded(RectangleF r, float radius)
{
    var p = new GraphicsPath();
    float d = radius * 2;
    p.AddArc(r.X, r.Y, d, d, 180, 90);
    p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    p.CloseFigure();
    return p;
}

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
var pngs = sizes.Select(sz =>
{
    using var bmp = Render(sz);
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}).ToList();

using (var fs = File.Create(Path.Combine(outDir, "ChromaSwitch.ico")))
using (var w = new BinaryWriter(fs))
{
    w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((short)1); w.Write((short)32);
        w.Write(pngs[i].Length); w.Write(offset);
        offset += pngs[i].Length;
    }
    foreach (var p in pngs) w.Write(p);
}

using (var logo = Render(256)) logo.Save(Path.Combine(outDir, "logo.png"), ImageFormat.Png);
Console.WriteLine("Icons written to " + Path.GetFullPath(outDir));
