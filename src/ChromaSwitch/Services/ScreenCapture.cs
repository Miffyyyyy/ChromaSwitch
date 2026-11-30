using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChromaSwitch.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ChromaSwitch.Services;

/// <summary>A captured monitor image as 32-bit BGRA pixels.</summary>
public sealed record CapturedFrame(int Width, int Height, int Stride, byte[] Pixels, string Method)
{
    /// <summary>True when (nearly) every pixel is black: the app blocked capture or used exclusive fullscreen.</summary>
    public bool IsBlank
    {
        get
        {
            long total = 0, dark = 0;
            for (int y = 0; y < Height; y += 7)
                for (int x = 0; x < Width; x += 7)
                {
                    int i = y * Stride + x * 4;
                    total++;
                    if (Pixels[i] + Pixels[i + 1] + Pixels[i + 2] < 12) dark++;
                }
            return total > 0 && dark >= total * 0.995;
        }
    }

    public BitmapSource ToBitmap()
    {
        var bmp = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, Pixels, Stride);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Writes a lossless PNG (atomically, so a half-written file never shows up).</summary>
    public void SavePng(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(ToBitmap()));
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// Full-resolution screenshots of one monitor. Uses DXGI Desktop Duplication (what OBS uses; works
/// with borderless and most fullscreen games and never includes the mouse cursor), falling back to
/// a GDI screen copy. The image is the game's own output, before any color adjustment, which is
/// what a reference should be.
/// </summary>
public static class ScreenCapture
{
    public static CapturedFrame? Capture(DisplayInfo display)
    {
        try
        {
            var frame = CaptureDuplication(display.GdiName);
            if (frame != null && !frame.IsBlank) return frame;
        }
        catch (Exception ex) { Logger.Warn("Desktop Duplication capture failed: " + ex.Message); }

        try { return CaptureGdi(display); }
        catch (Exception ex) { Logger.Error("GDI capture failed", ex); return null; }
    }

    static CapturedFrame? CaptureDuplication(string gdiName)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                {
                    using (output)
                    {
                        if (!string.Equals(output.Description.DeviceName, gdiName, StringComparison.OrdinalIgnoreCase)) continue;
                        using var output1 = output.QueryInterface<IDXGIOutput1>();
                        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, null!, out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
                        using (device)
                        using (context)
                        using (var dup = output1.DuplicateOutput(device!))
                            return GrabFrame(device!, context!, dup);
                    }
                }
            }
        }
        return null;
    }

    static CapturedFrame? GrabFrame(ID3D11Device device, ID3D11DeviceContext context, IDXGIOutputDuplication dup)
    {
        // The first frames after creating a duplication can be empty; retry briefly.
        for (int attempt = 0; attempt < 12; attempt++)
        {
            var result = dup.AcquireNextFrame(150, out var info, out var resource);
            if (result.Failure) continue;
            try
            {
                using var texture = resource!.QueryInterface<ID3D11Texture2D>();
                var desc = texture.Description;
                if (desc.Format != Format.B8G8R8A8_UNorm)
                {
                    Logger.Info($"Desktop Duplication format {desc.Format} (HDR?) — using GDI capture");
                    return null;
                }
                desc.Usage = ResourceUsage.Staging;
                desc.CPUAccessFlags = CpuAccessFlags.Read;
                desc.BindFlags = BindFlags.None;
                desc.MiscFlags = ResourceOptionFlags.None;
                using var staging = device.CreateTexture2D(desc);
                context.CopyResource(staging, texture);
                var map = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    int w = (int)desc.Width, h = (int)desc.Height, stride = w * 4;
                    var pixels = new byte[stride * h];
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(map.DataPointer + (nint)(y * map.RowPitch), pixels, y * stride, stride);
                    var frame = new CapturedFrame(w, h, stride, pixels, "Desktop Duplication");
                    // An all-black first frame with no present yet is just "nothing composed"; try again.
                    if (frame.IsBlank && info.LastPresentTime == 0 && attempt < 11) continue;
                    return frame;
                }
                finally { context.Unmap(staging, 0); }
            }
            finally
            {
                resource?.Dispose();
                dup.ReleaseFrame();
            }
        }
        return null;
    }

    static CapturedFrame CaptureGdi(DisplayInfo display)
    {
        var b = display.Bounds;
        int w = Math.Max(1, b.Width), h = Math.Max(1, b.Height);
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(b.Left, b.Top, 0, 0, new System.Drawing.Size(w, h), System.Drawing.CopyPixelOperation.SourceCopy);
        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            int stride = w * 4;
            var pixels = new byte[stride * h];
            for (int y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * stride, stride);
            return new CapturedFrame(w, h, stride, pixels, "GDI");
        }
        finally { bmp.UnlockBits(data); }
    }
}
