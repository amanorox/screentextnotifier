using System.IO;
using System.Text.Json;
using ScreenTextNotifier.Models;

namespace ScreenTextNotifier.Services;

public sealed class ConfigManager
{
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
        AppConfig? config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
        return Normalize(config ?? new AppConfig());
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
        config.TargetText ??= string.Empty;
        config.WaveFilePath ??= string.Empty;
        config.TtsText ??= "検知しました。{text}";
        return config;
    }
}
