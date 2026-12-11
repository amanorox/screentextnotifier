using System.Drawing;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace ScreenTextNotifier.Services;

public sealed class OcrService
{
    private readonly OcrEngine? _engine =
        OcrEngine.TryCreateFromLanguage(new Language("ja-JP"))
        ?? OcrEngine.TryCreateFromUserProfileLanguages();

    public bool IsAvailable => _engine is not null;

    public async Task<string> RecognizeAsync(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        if (_engine is null)
        {
            throw new InvalidOperationException(
                "Windows OCRエンジンを初期化できません。日本語言語パックが利用可能か確認してください。");
        }

        using InMemoryRandomAccessStream stream = await CreateRandomAccessStreamAsync(
            ScreenCaptureHelper.EncodeAsPng(bitmap));
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        using SoftwareBitmap softwareBitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied);

        OcrResult result = await _engine.RecognizeAsync(softwareBitmap);
        return Normalize(result.Text);
    }

    private static async Task<InMemoryRandomAccessStream> CreateRandomAccessStreamAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
        }

        stream.Seek(0);
        return stream;
    }

    private static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return string.Join(
            " ",
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
