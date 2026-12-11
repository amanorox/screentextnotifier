using System.IO;
using System.Media;
using System.Speech.Synthesis;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed class NotificationService : IDisposable
{
    private readonly SpeechSynthesizer _speech = new();
    private SoundPlayer? _wavePlayer;
    private bool _disposed;

    public Task PlayAsync(
        NotificationType type,
        string waveFilePath,
        string ttsText,
        string detectedText)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        switch (type)
        {
            case NotificationType.SystemSound:
                SystemSounds.Exclamation.Play();
                return Task.CompletedTask;

            case NotificationType.WaveFile:
                if (string.IsNullOrWhiteSpace(waveFilePath))
                {
                    throw new InvalidOperationException("WAVファイルのパスが指定されていません。");
                }

                if (!File.Exists(waveFilePath))
                {
                    throw new FileNotFoundException("指定されたWAVファイルが見つかりません。", waveFilePath);
                }

                _wavePlayer?.Dispose();
                _wavePlayer = new SoundPlayer(waveFilePath);
                _wavePlayer.Play();

                return Task.CompletedTask;

            case NotificationType.TextToSpeech:
                string phrase = string.IsNullOrWhiteSpace(ttsText)
                    ? detectedText
                    : ttsText.Replace("{text}", detectedText, StringComparison.Ordinal);
                if (!string.IsNullOrWhiteSpace(phrase))
                {
                    _speech.SpeakAsync(phrase);
                }

                return Task.CompletedTask;

            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, "通知方法が不正です。");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _speech.SpeakAsyncCancelAll();
        _speech.Dispose();
        _wavePlayer?.Dispose();
        _wavePlayer = null;
        _disposed = true;
    }
}
