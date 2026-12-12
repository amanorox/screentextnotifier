using System.IO;
using System.Text.Json;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed class ConfigManager
{
    public const int MaxRules = 10;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _path;

    public ConfigManager()
    {
        _path = Path.Combine(AppContext.BaseDirectory, "config.json");
    }

    public AppConfig Load()
    {
        if (!File.Exists(_path))
        {
            return new AppConfig();
        }

        string json = File.ReadAllText(_path);
        using JsonDocument document = JsonDocument.Parse(json);
        AppConfig config;
        if (document.RootElement.TryGetProperty("Rules", out _))
        {
            config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
            if (!document.RootElement.TryGetProperty("X", out _) &&
                document.RootElement.TryGetProperty("Rules", out JsonElement rules) &&
                rules.ValueKind == JsonValueKind.Array &&
                rules.GetArrayLength() > 0)
            {
                JsonElement firstRule = rules[0];
                config.X = firstRule.TryGetProperty("X", out JsonElement x)
                    ? x.GetInt32()
                    : config.X;
                config.Y = firstRule.TryGetProperty("Y", out JsonElement y)
                    ? y.GetInt32()
                    : config.Y;
                config.Width = firstRule.TryGetProperty("Width", out JsonElement width)
                    ? width.GetInt32()
                    : config.Width;
                config.Height = firstRule.TryGetProperty("Height", out JsonElement height)
                    ? height.GetInt32()
                    : config.Height;
                config.UpscaleSmallImages =
                    !firstRule.TryGetProperty("UpscaleSmallImages", out JsonElement upscale) ||
                    upscale.GetBoolean();
                config.IntervalMs =
                    firstRule.TryGetProperty("IntervalMs", out JsonElement interval)
                        ? interval.GetInt32()
                        : config.IntervalMs;
                config.CooldownSeconds =
                    firstRule.TryGetProperty("CooldownSeconds", out JsonElement cooldown)
                        ? cooldown.GetInt32()
                        : config.CooldownSeconds;
            }
        }
        else
        {
            LegacyAppConfig? legacy =
                JsonSerializer.Deserialize<LegacyAppConfig>(json, JsonOptions);
            config = new AppConfig();
            if (legacy is not null)
            {
                config.X = legacy.X;
                config.Y = legacy.Y;
                config.Width = legacy.Width;
                config.Height = legacy.Height;
                config.UpscaleSmallImages = legacy.UpscaleSmallImages;
                config.IntervalMs = legacy.IntervalMs;
                config.CooldownSeconds = legacy.CooldownSeconds;
                config.Rules.Add(new MonitorRuleConfig
                {
                    Name = "設定 1",
                    TargetText = legacy.TargetText,
                    UseRegex = legacy.UseRegex,
                    CaseSensitive = legacy.CaseSensitive,
                    NotificationType = legacy.NotificationType,
                    WaveFilePath = legacy.WaveFilePath,
                    TtsText = legacy.TtsText
                });
            }
        }

        return Normalize(config);
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string json = JsonSerializer.Serialize(Normalize(config), JsonOptions);
        File.WriteAllText(_path, json);
    }

    private static AppConfig Normalize(AppConfig config)
    {
        config.Width = Math.Max(1, config.Width);
        config.Height = Math.Max(1, config.Height);
        config.IntervalMs = Math.Max(100, config.IntervalMs);
        config.CooldownSeconds = Math.Clamp(config.CooldownSeconds, 0, 60);
        config.TtsVoice ??= string.Empty;
        config.Rules ??= [];
        if (config.Rules.Count > MaxRules)
        {
            config.Rules = config.Rules.Take(MaxRules).ToList();
        }

        foreach (MonitorRuleConfig rule in config.Rules)
        {
            if (rule.Id == Guid.Empty)
            {
                rule.Id = Guid.NewGuid();
            }

            rule.Name = string.IsNullOrWhiteSpace(rule.Name)
                ? $"設定 {config.Rules.IndexOf(rule) + 1}"
                : rule.Name.Trim();
            rule.TargetText ??= string.Empty;
            rule.WaveFilePath ??= string.Empty;
            rule.TtsText ??= "検知しました。{text}";
        }

        return config;
    }

    private sealed class LegacyAppConfig
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; } = 400;
        public int Height { get; set; } = 100;
        public string TargetText { get; set; } = string.Empty;
        public bool UseRegex { get; set; }
        public bool CaseSensitive { get; set; }
        public bool UpscaleSmallImages { get; set; } = true;
        public int IntervalMs { get; set; } = 500;
        public int CooldownSeconds { get; set; } = 3;

        [System.Text.Json.Serialization.JsonConverter(
            typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
        public NotificationType NotificationType { get; set; }
        public string WaveFilePath { get; set; } = string.Empty;
        public string TtsText { get; set; } = "検知しました。{text}";
    }
}
