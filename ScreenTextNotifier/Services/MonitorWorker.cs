using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed class MonitorProgressEventArgs : EventArgs
{
    public Guid RuleId { get; init; }
    public required string RuleName { get; init; }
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
        List<RuleRuntime> rules = sourceConfig.Rules
            .Take(ConfigManager.MaxRules)
            .Select(Clone)
            .Select(rule => new RuleRuntime(
                rule,
                TimeSpan.FromSeconds(
                    Math.Clamp(sourceConfig.CooldownSeconds, 0, 60))))
            .ToList();
        if (rules.Count == 0)
        {
            return;
        }

        Rectangle region = new(
            sourceConfig.X,
            sourceConfig.Y,
            sourceConfig.Width,
            sourceConfig.Height);
        byte[]? previousPixels = null;
        string recognizedText = string.Empty;
        using var timer = new PeriodicTimer(
            TimeSpan.FromMilliseconds(Math.Max(100, sourceConfig.IntervalMs)));
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using Bitmap captured = ScreenCaptureHelper.Capture(
                    region,
                    sourceConfig.UpscaleSmallImages);
                byte[] currentPixels = ScreenCaptureHelper.GetPixelBytes(captured);
                BitmapSource preview = ScreenCaptureHelper.ToBitmapSource(captured);
                bool changed =
                    previousPixels is null ||
                    !previousPixels.SequenceEqual(currentPixels);
                if (changed)
                {
                    recognizedText =
                        await _ocr.RecognizeAsync(captured, cancellationToken);
                    previousPixels = currentPixels;
                }

                foreach (RuleRuntime rule in rules)
                {
                    await ProcessRuleAsync(
                        rule,
                        recognizedText,
                        preview,
                        sourceConfig.TtsVoice,
                        cancellationToken);
                }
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

    private async Task ProcessRuleAsync(
        RuleRuntime rule,
        string recognizedText,
        BitmapSource preview,
        string ttsVoice,
        CancellationToken cancellationToken)
    {
        MonitorRuleConfig config = rule.Config;
        bool matched = IsMatch(recognizedText, config, rule.Regex);
        bool notify = matched
            && !rule.IsDetected
            && DateTimeOffset.UtcNow - rule.LastNotification
                >= rule.Cooldown;

        if (notify)
        {
            await _notifications.PlayAsync(
                config.NotificationType,
                config.WaveFilePath,
                config.TtsText,
                recognizedText,
                ttsVoice);
            rule.LastNotification = DateTimeOffset.UtcNow;
        }

        rule.IsDetected = matched;
        Progress?.Invoke(
            this,
            new MonitorProgressEventArgs
            {
                RuleId = config.Id,
                RuleName = config.Name,
                RecognizedText = recognizedText,
                Preview = preview,
                WasDetected = notify
            });
    }

    private static bool IsMatch(
        string text,
        MonitorRuleConfig config,
        Regex? regex)
    {
        if (config.UseRegex)
        {
            return regex?.IsMatch(text) == true;
        }

        string normalizedText = OcrService.Normalize(text);
        string normalizedTarget = OcrService.Normalize(config.TargetText);

        return normalizedText.Contains(
            normalizedTarget,
            config.CaseSensitive
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase);
    }

    private static MonitorRuleConfig Clone(MonitorRuleConfig config) => new()
    {
        Id = config.Id,
        Name = config.Name,
        TargetText = config.TargetText,
        UseRegex = config.UseRegex,
        CaseSensitive = config.CaseSensitive,
        NotificationType = config.NotificationType,
        WaveFilePath = config.WaveFilePath,
        TtsText = config.TtsText
    };

    private sealed class RuleRuntime
    {
        public RuleRuntime(MonitorRuleConfig config, TimeSpan cooldown)
        {
            Config = config;
            Cooldown = cooldown;
            Regex = config.UseRegex
                ? new Regex(
                    config.TargetText,
                    config.CaseSensitive
                        ? RegexOptions.None
                        : RegexOptions.IgnoreCase)
                : null;
        }

        public MonitorRuleConfig Config { get; }
        public TimeSpan Cooldown { get; }
        public Regex? Regex { get; }
        public bool IsDetected { get; set; }
        public DateTimeOffset LastNotification { get; set; } = DateTimeOffset.MinValue;
    }
}
