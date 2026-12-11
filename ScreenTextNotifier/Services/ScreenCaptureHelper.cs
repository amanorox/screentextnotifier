using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace ScreenTextNotifier.Services;

public static class ScreenCaptureHelper
{
    public static Bitmap Capture(Rectangle region, bool upscaleSmallImage)
    {
        if (region.Width <= 0 || region.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(region), "監視領域の幅と高さは1ピクセル以上必要です。");
        }

        var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        try
        {
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(
                    region.X,
                    region.Y,
                    0,
                    0,
                    new System.Drawing.Size(region.Width, region.Height),
                    CopyPixelOperation.SourceCopy);
            }

            return upscaleSmallImage && bitmap.Height < 100
                ? UpscaleAndDispose(bitmap)
                : bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static byte[] GetPixelBytes(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        Rectangle bounds = new(0, 0, bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            int byteCount = checked(Math.Abs(data.Stride) * data.Height);
            byte[] pixels = new byte[byteCount];
            Marshal.Copy(data.Scan0, pixels, 0, byteCount);
            return pixels;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public static byte[] EncodeAsPng(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public static BitmapSource ToBitmapSource(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        using var stream = new MemoryStream(EncodeAsPng(bitmap));
        var image = new BitmapImage
        {
            CacheOption = BitmapCacheOption.OnLoad,
            CreateOptions = BitmapCreateOptions.None
        };
        image.BeginInit();
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static Bitmap UpscaleAndDispose(Bitmap source)
    {
        var upscaled = new Bitmap(
            checked(source.Width * 2),
            checked(source.Height * 2),
            PixelFormat.Format32bppArgb);

        try
        {
            using (var graphics = Graphics.FromImage(upscaled))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.SmoothingMode = SmoothingMode.HighQuality;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(
                    source,
                    new Rectangle(0, 0, upscaled.Width, upscaled.Height),
                    new Rectangle(0, 0, source.Width, source.Height),
                    GraphicsUnit.Pixel);
            }

            source.Dispose();
            return upscaled;
        }
        catch
        {
            upscaled.Dispose();
            throw;
        }
    }
}
