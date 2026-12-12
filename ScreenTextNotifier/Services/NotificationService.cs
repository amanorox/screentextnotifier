using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed record VoiceOption(string Name, string DisplayName);

public sealed class NotificationService : IDisposable
{
    private const int SvsFlagsAsync = 1;
    private const int SvsfPurgeBeforeSpeak = 2;

    private readonly Thread _speechThread;
    private readonly Dispatcher _speechDispatcher;
    private dynamic? _spVoice;
    private string? _defaultVoiceId;
    private SoundPlayer? _wavePlayer;
    private volatile bool _disposed;

    public NotificationService()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim(false);
        _speechThread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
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
            finally
            {
                ready.Set();
            }

            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "SapiVoiceThread"
        };
        _speechThread.SetApartmentState(ApartmentState.STA);
        _speechThread.Start();
        ready.Wait();
        _speechDispatcher = dispatcher
            ?? throw new InvalidOperationException("音声合成スレッドのDispatcherを初期化できませんでした。");
    }

    public IReadOnlyList<VoiceOption> GetAvailableVoices()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_speechDispatcher.HasShutdownStarted || _speechDispatcher.HasShutdownFinished)
        {
            return [];
        }

        return _speechDispatcher.Invoke(() =>
        {
            if (_disposed || _spVoice is null)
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

                return (IReadOnlyList<VoiceOption>)result;
            }
            catch
            {
                return [];
            }
        });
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
                    if (_speechDispatcher.HasShutdownStarted || _speechDispatcher.HasShutdownFinished)
                    {
                        throw new ObjectDisposedException(nameof(NotificationService));
                    }

                    return _speechDispatcher.InvokeAsync(() =>
                    {
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        if (_spVoice is null)
                        {
                            throw new InvalidOperationException("音声合成エンジン (SAPI.SpVoice) を初期化できません。");
                        }

                        ApplyVoiceLocked(ttsVoice);
                        _spVoice.Speak(phrase, SvsFlagsAsync);
                    }).Task;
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
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (!_speechDispatcher.HasShutdownStarted && !_speechDispatcher.HasShutdownFinished)
        {
            try
            {
                _speechDispatcher.Invoke(() =>
                {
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

                        _spVoice = null;
                    }
                });
            }
            catch
            {
            }

            _speechDispatcher.InvokeShutdown();
        }

        if (_speechThread.IsAlive && Thread.CurrentThread != _speechThread)
        {
            _speechThread.Join(TimeSpan.FromSeconds(2));
        }

        _wavePlayer?.Dispose();
        _wavePlayer = null;
    }
}
