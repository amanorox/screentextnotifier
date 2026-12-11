using System.Drawing;
using System.IO;
using System.Reflection;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed class OcrService : IDisposable
{
    private const string DetectorName = "ch_PP-OCRv5_mobile_det.onnx";
    private const string ClassifierName = "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx";
    private const string RecognizerName = "ch_PP-OCRv5_rec_mobile.onnx";
    private const string DictionaryName = "ppocrv5_dict.txt";

    private static readonly RapidOcrOptions Options =
        RapidOcrOptions.Default with { DoAngle = false };

    private readonly RapidOcr? _engine;
    private readonly Exception? _initializationError;
    private bool _disposed;

    public OcrService(OcrExecutionProvider requestedProvider = OcrExecutionProvider.Auto)
    {
        try
        {
            string modelDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenTextNotifier",
                "ocr-models",
                "pp-ocr-v5");

            string detectorPath = ExtractModel(DetectorName, modelDirectory);
            string classifierPath = ExtractModel(ClassifierName, modelDirectory);
            string recognizerPath = ExtractModel(RecognizerName, modelDirectory);
            string dictionaryPath = ExtractModel(DictionaryName, modelDirectory);

            using SessionOptions sessionOptions = RapidOcr.GetDefaultSessionOptions();
            OcrExecutionProvider provider = requestedProvider;
            if (provider == OcrExecutionProvider.Auto)
            {
                provider = TryAppendProvider(
                    sessionOptions,
                    OcrExecutionProvider.DirectML)
                    ? OcrExecutionProvider.DirectML
                    : OcrExecutionProvider.Cpu;
            }
            else
            {
                AppendProvider(sessionOptions, provider);
            }

            _engine = new RapidOcr();
            _engine.InitModels(
                detectorPath,
                classifierPath,
                recognizerPath,
                dictionaryPath,
                sessionOptions);
            ActiveExecutionProvider = provider;
        }
        catch (Exception ex)
        {
            _initializationError = ex;
            _engine?.Dispose();
            _engine = null;
        }
    }

    public bool IsAvailable => _engine is not null && !_disposed;

    public string? InitializationError => _initializationError?.Message;

    public OcrExecutionProvider ActiveExecutionProvider { get; private set; } =
        OcrExecutionProvider.Cpu;

    public async Task<string> RecognizeAsync(
        Bitmap bitmap,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_engine is null)
        {
            throw new InvalidOperationException(
                $"RapidOCRエンジンを初期化できません。: {_initializationError?.Message}",
                _initializationError);
        }

        using SKBitmap image = SKBitmap.Decode(ScreenCaptureHelper.EncodeAsPng(bitmap))
            ?? throw new InvalidOperationException("キャプチャ画像をRapidOCR用に変換できません。");

        OcrResult result = await _engine.DetectAsync(
            image,
            Options,
            progress: null,
            cancellationToken);
        return Normalize(result.StrRes);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine?.Dispose();
    }

    private static string ExtractModel(string fileName, string modelDirectory)
    {
        Directory.CreateDirectory(modelDirectory);
        string path = Path.Combine(modelDirectory, fileName);
        if (File.Exists(path))
        {
            return path;
        }

        Assembly assembly = typeof(OcrService).Assembly;
        string resourceName = $"ScreenTextNotifier.OcrModels.{fileName}";
        using Stream resource = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"RapidOCRモデル '{fileName}' が実行ファイルに埋め込まれていません。");
        string temporaryPath = Path.Combine(modelDirectory, $"{fileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                resource.CopyTo(output);
            }

            try
            {
                File.Move(temporaryPath, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                File.Delete(temporaryPath);
            }
        }
        catch
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }

        return path;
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

    private static bool TryAppendProvider(
        SessionOptions options,
        OcrExecutionProvider provider)
    {
        try
        {
            AppendProvider(options, provider);
            return true;
        }
        catch (Exception ex) when (ex is
            DllNotFoundException or
            EntryPointNotFoundException or
            InvalidOperationException or
            OnnxRuntimeException or
            PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static void AppendProvider(
        SessionOptions options,
        OcrExecutionProvider provider)
    {
        try
        {
            switch (provider)
            {
                case OcrExecutionProvider.DirectML:
                    options.AppendExecutionProvider_DML(0);
                    break;
                case OcrExecutionProvider.Rocm:
                    options.AppendExecutionProvider_ROCm(0);
                    break;
                case OcrExecutionProvider.Auto:
                    throw new ArgumentOutOfRangeException(
                        nameof(provider),
                        provider,
                        "自動選択は事前に解決してください。");
                case OcrExecutionProvider.Cpu:
                    options.AppendExecutionProvider_CPU(0);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(provider), provider, null);
            }
        }
        catch (Exception ex) when (provider != OcrExecutionProvider.Cpu)
        {
            string providerName =
                provider == OcrExecutionProvider.Rocm ? "ROCm/HIP" : "DirectML";
            throw new InvalidOperationException(
                $"{providerName} execution provider を初期化できません。このWindows配布では" +
                (provider == OcrExecutionProvider.Rocm
                    ? "ROCmは同梱されていません。対応するONNX Runtimeランタイムが必要です。"
                    : "DirectMLランタイムまたは対応GPUドライバーを確認してください。"),
                ex);
        }
    }
}
