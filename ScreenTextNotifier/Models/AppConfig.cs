using System.Text.Json.Serialization;

namespace ScreenTextNotifier.Models;

public enum NotificationType
{
    SystemSound,
    WaveFile,
    TextToSpeech
}

public enum OcrExecutionProvider
{
    Auto,
    DirectML,
    Rocm,
    Cpu
}

public sealed class AppConfig
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 400;
    public int Height { get; set; } = 100;
    public bool UpscaleSmallImages { get; set; } = true;
    public int IntervalMs { get; set; } = 500;
    public int CooldownSeconds { get; set; } = 3;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OcrExecutionProvider OcrExecutionProvider { get; set; } =
        OcrExecutionProvider.Auto;
    public string TtsVoice { get; set; } = string.Empty;

    public List<MonitorRuleConfig> Rules { get; set; } = [];
}

public sealed class MonitorRuleConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "設定 1";
    public string TargetText { get; set; } = string.Empty;
    public bool UseRegex { get; set; }
    public bool CaseSensitive { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public NotificationType NotificationType { get; set; } = NotificationType.SystemSound;

    public string WaveFilePath { get; set; } = string.Empty;
    public string TtsText { get; set; } = "検知しました。{text}";
}
