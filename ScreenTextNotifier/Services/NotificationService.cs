using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed record VoiceOption(string Name, string DisplayName);

public sealed class NotificationService : IDisposable
{
    private const int SvsFlagsAsync = 1;
    private const int SvsfPurgeBeforeSpeak = 2;

    private readonly object _speechLock = new();
    private readonly dynamic? _spVoice;
    private readonly string? _defaultVoiceId;
    private SoundPlayer? _wavePlayer;
    private bool _disposed;

    public NotificationService()
    {
        try
        {
            Type? spVoiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (spVoiceType is not null)
            {
                _spVoice = Activator.CreateInstance(spVoiceType);
                _defaultVoiceId = _spVoice?.Voice?.Id as string;
            }
        }
        catch
        {
            _spVoice = null;
            _defaultVoiceId = null;
        }
    }

    public IReadOnlyList<VoiceOption> GetAvailableVoices()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_speechLock)
        {
            if (_spVoice is null)
            {
                return [];
            }

            try
            {
                dynamic tokens = _spVoice.GetVoices();
                int count = (int)tokens.Count;
                var result = new List<VoiceOption>(count);
                for (int i = 0; i < count; i++)
                {
                    dynamic token = tokens.Item(i);
                    string? name = TryGetAttribute(token, "Name");
                    string? description = token.GetDescription() as string;
                    string? id = token.Id as string;
                    string voiceKey = !string.IsNullOrWhiteSpace(name)
                        ? name
                        : !string.IsNullOrWhiteSpace(description)
                            ? description
                            : id ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(voiceKey))
                    {
                        continue;
                    }

                    string displayName = !string.IsNullOrWhiteSpace(description)
                        ? description
                        : voiceKey;
                    result.Add(new VoiceOption(voiceKey, displayName));
                }

                return result;
            }
            catch
            {
                return [];
            }
        }
    }

    public Task PlayAsync(
        NotificationType type,
        string waveFilePath,
        string ttsText,
        string detectedText,
        string ttsVoice = "")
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
                    lock (_speechLock)
                    {
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        if (_spVoice is null)
                        {
                            throw new InvalidOperationException("音声合成エンジン (SAPI.SpVoice) を初期化できません。");
                        }

                        ApplyVoiceLocked(ttsVoice);
                        _spVoice.Speak(phrase, SvsFlagsAsync);
                    }
                }

                return Task.CompletedTask;

            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, "通知方法が不正です。");
        }
    }

    private void ApplyVoiceLocked(string ttsVoice)
    {
        if (_spVoice is null)
        {
            return;
        }

        dynamic? targetToken = null;
        if (!string.IsNullOrWhiteSpace(ttsVoice))
        {
            targetToken = FindVoiceTokenLocked(ttsVoice);
        }

        if (targetToken is null && !string.IsNullOrWhiteSpace(_defaultVoiceId))
        {
            targetToken = FindVoiceTokenByIdLocked(_defaultVoiceId);
        }

        if (targetToken is null)
        {
            return;
        }

        string? currentVoiceId = _spVoice.Voice?.Id as string;
        string? targetVoiceId = targetToken.Id as string;
        if (!string.Equals(currentVoiceId, targetVoiceId, StringComparison.OrdinalIgnoreCase))
        {
            _spVoice.Voice = targetToken;
        }
    }

    private dynamic? FindVoiceTokenLocked(string voiceName)
    {
        dynamic tokens = _spVoice!.GetVoices();
        int count = (int)tokens.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic token = tokens.Item(i);
            string? name = TryGetAttribute(token, "Name");
            string? description = token.GetDescription() as string;
            string? id = token.Id as string;
            if (string.Equals(name, voiceName, StringComparison.Ordinal) ||
                string.Equals(description, voiceName, StringComparison.Ordinal) ||
                string.Equals(id, voiceName, StringComparison.OrdinalIgnoreCase))
            {
                return token;
            }
        }

        return null;
    }

    private dynamic? FindVoiceTokenByIdLocked(string voiceId)
    {
        dynamic tokens = _spVoice!.GetVoices();
        int count = (int)tokens.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic token = tokens.Item(i);
            string? id = token.Id as string;
            if (string.Equals(id, voiceId, StringComparison.OrdinalIgnoreCase))
            {
                return token;
            }
        }

        return null;
    }

    private static string? TryGetAttribute(dynamic token, string attributeName)
    {
        try
        {
            return token.GetAttribute(attributeName) as string;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_speechLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_spVoice is not null)
            {
                try
                {
                    _spVoice.Speak(string.Empty, SvsFlagsAsync | SvsfPurgeBeforeSpeak);
                }
                catch
                {
                }

                try
                {
                    Marshal.FinalReleaseComObject(_spVoice);
                }
                catch
                {
                }
            }

            _wavePlayer?.Dispose();
            _wavePlayer = null;
            _disposed = true;
        }
    }
}
