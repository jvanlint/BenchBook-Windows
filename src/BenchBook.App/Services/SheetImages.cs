using System.Runtime.InteropServices.WindowsRuntime;
using BenchBook.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace BenchBook.App.Services;

/// <summary>
/// Pictures for the entry sheet PDF, made with Windows Imaging Component: the
/// right way up, no bigger than it needs for print, on white, as a JPEG.
/// Called off the UI thread.
/// </summary>
internal static class SheetImages
{
    /// <summary>Long side, in pixels: about 300 dpi across an A4 page's margins.</summary>
    public const int MaxPixels = 2400;

    /// <summary>The picture, or null if the file is missing or Windows can't decode it.</summary>
    public static SheetImage? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return LoadAsync(File.ReadAllBytes(path)).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return null; // Left out of the sheet, as the spec says.
        }
    }

    private static async Task<SheetImage?> LoadAsync(byte[] data)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(data.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        var frame = await decoder.GetFrameAsync(0);
        var (width, height) = (frame.OrientedPixelWidth, frame.OrientedPixelHeight);
        if (width == 0 || height == 0) return null;

        var scale = Math.Min(1.0, MaxPixels / (double)Math.Max(width, height));
        var (w, h) = ((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
        var transform = new BitmapTransform { InterpolationMode = BitmapInterpolationMode.Fant };
        (transform.ScaledWidth, transform.ScaledHeight) = frame.OrientedPixelWidth != frame.PixelWidth ? (h, w) : (w, h);
        var pixels = await frame.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var bytes = pixels.DetachPixelData();

        // Transparent parts print as white paper.
        for (var i = 0; i < bytes.Length; i += 4)
        {
            var alpha = bytes[i + 3];
            if (alpha == 255) continue;
            for (var c = 0; c < 3; c++) bytes[i + c] = (byte)((bytes[i + c] * alpha + 255 * (255 - alpha)) / 255);
            bytes[i + 3] = 255;
        }

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.88f, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, bytes);
        await encoder.FlushAsync();

        var result = new byte[output.Size];
        output.Seek(0);
        await output.AsStreamForRead().ReadExactlyAsync(result);
        return new SheetImage(result, (int)w, (int)h);
    }
}
