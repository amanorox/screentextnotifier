using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed class MonitorProgressEventArgs : EventArgs
{
    public required string RecognizedText { get; init; }
    public required BitmapSource Preview { get; init; }
    public bool WasDetected { get; init; }
}

public sealed class MonitorWorker
{
    private readonly OcrService _ocr;
    private readonly NotificationService _notifications;
    private CancellationTokenSource? _cancellation;
    private Task? _workerTask;

    public event EventHandler<MonitorProgressEventArgs>? Progress;
    public event EventHandler<Exception>? Error;

    public bool IsRunning => _workerTask is { IsCompleted: false };

    public MonitorWorker(OcrService ocr, NotificationService notifications)
    {
        _ocr = ocr;
        _notifications = notifications;
    }

    public void Start(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (IsRunning)
        {
            throw new InvalidOperationException("監視は既に開始されています。");
        }

        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        CancellationToken token = _cancellation.Token;
        _workerTask = Task.Run(() => RunAsync(config, token), CancellationToken.None);
    }

    public async Task StopAsync()
    {
        if (_cancellation is null)
        {
            return;
        }

        _cancellation.Cancel();
        if (_workerTask is not null)
        {
            try
            {
                await _workerTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cancellation.Dispose();
        _cancellation = null;
        _workerTask = null;
    }

    private async Task RunAsync(AppConfig sourceConfig, CancellationToken cancellationToken)
    {
        AppConfig config = Clone(sourceConfig);
        Regex? regex = config.UseRegex
            ? new Regex(
                config.TargetText,
                config.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase)
            : null;
        Rectangle region = new(config.X, config.Y, config.Width, config.Height);
        byte[]? previousPixels = null;
        string recognizedText = string.Empty;
        bool isDetected = false;
        DateTimeOffset lastNotification = DateTimeOffset.MinValue;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(config.IntervalMs));
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using Bitmap captured = ScreenCaptureHelper.Capture(
                    region,
                    config.UpscaleSmallImages);
                byte[] currentPixels = ScreenCaptureHelper.GetPixelBytes(captured);
                BitmapSource preview = ScreenCaptureHelper.ToBitmapSource(captured);
                bool changed = previousPixels is null || !previousPixels.SequenceEqual(currentPixels);

                if (changed)
                {
                    recognizedText = await _ocr.RecognizeAsync(captured, cancellationToken);
                    previousPixels = currentPixels;
                }

                bool matched = IsMatch(recognizedText, config, regex);
                bool notify = matched
                    && !isDetected
                    && DateTimeOffset.UtcNow - lastNotification
                        >= TimeSpan.FromSeconds(config.CooldownSeconds);

                if (notify)
                {
                    await _notifications.PlayAsync(
                        config.NotificationType,
                        config.WaveFilePath,
                        config.TtsText,
                        recognizedText);
                    lastNotification = DateTimeOffset.UtcNow;
                }

                isDetected = matched;
                Progress?.Invoke(
                    this,
                    new MonitorProgressEventArgs
                    {
                        RecognizedText = recognizedText,
                        Preview = preview,
                        WasDetected = notify
                    });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Error?.Invoke(this, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private static bool IsMatch(string text, AppConfig config, Regex? regex)
    {
        if (config.UseRegex)
        {
            return regex?.IsMatch(text) == true;
        }

        return text.Contains(
            config.TargetText,
            config.CaseSensitive
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase);
    }

    private static AppConfig Clone(AppConfig config) => new()
    {
        X = config.X,
        Y = config.Y,
        Width = config.Width,
        Height = config.Height,
        TargetText = config.TargetText,
        UseRegex = config.UseRegex,
        CaseSensitive = config.CaseSensitive,
        UpscaleSmallImages = config.UpscaleSmallImages,
        IntervalMs = Math.Max(100, config.IntervalMs),
        CooldownSeconds = Math.Clamp(config.CooldownSeconds, 0, 60),
        NotificationType = config.NotificationType,
        WaveFilePath = config.WaveFilePath,
        TtsText = config.TtsText
    };
}
