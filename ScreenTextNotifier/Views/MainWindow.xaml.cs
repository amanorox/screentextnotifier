using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ScreenTextNotifier.Models;
using ScreenTextNotifier.Services;

namespace ScreenTextNotifier.Views;

public partial class MainWindow : Window
{
    private const int MaxLogItems = 50;
    private readonly AppConfig _config;
    private readonly ConfigManager _configManager = new();
    private readonly OcrService _ocr = new();
    private readonly NotificationService _notifications = new();
    private readonly MonitorWorker _worker;
    private Rectangle? _selectedRegion;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        _worker = new MonitorWorker(_ocr, _notifications);
        _worker.Progress += Worker_Progress;
        _worker.Error += Worker_Error;

        try
        {
            _config = _configManager.Load();
        }
        catch (Exception ex)
        {
            _config = new AppConfig();
            StatusText.Text = $"設定の読み込みに失敗しました: {ex.Message}";
        }

        ApplyConfigToUi();
        if (!_ocr.IsAvailable)
        {
            StartStopButton.IsEnabled = false;
            StatusText.Text = $"RapidOCRエンジンを初期化できません: {_ocr.InitializationError}";
        }
    }

    private void SelectRegionButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        try
        {
            var selector = new RegionSelectorWindow();
            if (selector.ShowDialog() == true && selector.SelectedRegion.HasValue)
            {
                _selectedRegion = selector.SelectedRegion.Value;
                UpdateRegionText();
                StatusText.Text = "監視範囲を選択しました。";
            }
        }
        finally
        {
            Show();
            Activate();
        }
    }

    private async void StartStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_worker.IsRunning)
        {
            await StopMonitoringAsync();
            return;
        }

        try
        {
            AppConfig current = ReadConfigFromUi();
            ValidateStartConfig(current);
            _worker.Start(current);
            SetMonitoringState(true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "監視を開始できません",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void NotificationComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        NotificationType type = GetSelectedNotificationType();
        BrowseButton.IsEnabled = type == NotificationType.WaveFile;
        switch (type)
        {
            case NotificationType.SystemSound:
                NotificationValueTextBox.IsEnabled = false;
                NotificationHintText.Text = "Windowsのシステム警告音を再生します。";
                break;
            case NotificationType.WaveFile:
                NotificationValueTextBox.IsEnabled = true;
                NotificationHintText.Text = "再生する .wav ファイルのパスを指定してください。";
                break;
            case NotificationType.TextToSpeech:
                NotificationValueTextBox.IsEnabled = true;
                NotificationHintText.Text = "読み上げ文です。{text} はOCRで認識した文字列に置換されます。";
                break;
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "WAVファイル (*.wav)|*.wav",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            NotificationValueTextBox.Text = dialog.FileName;
        }
    }

    private async void TestNotificationButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _notifications.PlayAsync(
                GetSelectedNotificationType(),
                GetSelectedNotificationType() == NotificationType.WaveFile
                    ? NotificationValueTextBox.Text.Trim()
                    : string.Empty,
                GetSelectedNotificationType() == NotificationType.TextToSpeech
                    ? NotificationValueTextBox.Text
                    : string.Empty,
                "テスト");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "通知テストに失敗しました",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Worker_Progress(object? sender, MonitorProgressEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing)
            {
                return;
            }

            PreviewImage.Source = e.Preview;
            RecognizedTextBlock.Text = string.IsNullOrEmpty(e.RecognizedText)
                ? "(文字列なし)"
                : e.RecognizedText;

            if (e.WasDetected)
            {
                DetectionLogListBox.Items.Insert(
                    0,
                    $"[{DateTime.Now:HH:mm:ss}] 検知: \"{e.RecognizedText}\"");
                while (DetectionLogListBox.Items.Count > MaxLogItems)
                {
                    DetectionLogListBox.Items.RemoveAt(DetectionLogListBox.Items.Count - 1);
                }
            }
        });
    }

    private void Worker_Error(object? sender, Exception e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_closing)
            {
                StatusText.Text = $"監視エラー: {e.Message}";
            }
        });
    }

    private async void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        e.Cancel = true;
        try
        {
            await StopMonitoringAsync();
            _configManager.Save(ReadConfigFromUiForSave());
            _notifications.Dispose();
            _ocr.Dispose();
            Close();
        }
        catch (Exception ex)
        {
            _closing = false;
            e.Cancel = false;
            MessageBox.Show(
                $"終了処理に失敗しました。\n\n{ex}",
                "ScreenTextNotifier",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task StopMonitoringAsync()
    {
        SetMonitoringState(false, "停止中...");
        await _worker.StopAsync();
        SetMonitoringState(false);
    }

    private void SetMonitoringState(bool running, string? status = null)
    {
        StartStopButton.Content = running ? "監視停止" : "監視開始";
        StartStopButton.Background = running
            ? new SolidColorBrush(Colors.Firebrick)
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(41, 121, 216));
        SelectRegionButton.IsEnabled = !running;
        StatusText.Text = status ?? (running ? "監視中..." : "待機中");
    }

    private void ApplyConfigToUi()
    {
        if (_config.Width > 0 && _config.Height > 0)
        {
            _selectedRegion = new Rectangle(
                _config.X,
                _config.Y,
                _config.Width,
                _config.Height);
        }

        TargetTextBox.Text = _config.TargetText;
        RegexCheckBox.IsChecked = _config.UseRegex;
        CaseSensitiveCheckBox.IsChecked = _config.CaseSensitive;
        UpscaleCheckBox.IsChecked = _config.UpscaleSmallImages;
        IntervalTextBox.Text = _config.IntervalMs.ToString();
        CooldownTextBox.Text = _config.CooldownSeconds.ToString();
        SelectNotificationType(_config.NotificationType);
        NotificationValueTextBox.Text = _config.NotificationType == NotificationType.TextToSpeech
            ? _config.TtsText
            : _config.WaveFilePath;
        UpdateRegionText();
        NotificationComboBox_SelectionChanged(
            NotificationComboBox,
            new SelectionChangedEventArgs(
                ComboBox.SelectionChangedEvent,
                Array.Empty<object>(),
                Array.Empty<object>()));
    }

    private AppConfig ReadConfigFromUi()
    {
        if (!int.TryParse(IntervalTextBox.Text, out int interval) || interval < 100)
        {
            throw new FormatException("監視間隔は100以上の整数で指定してください。");
        }

        if (!int.TryParse(CooldownTextBox.Text, out int cooldown) || cooldown is < 0 or > 60)
        {
            throw new FormatException("クールダウンは0～60の整数で指定してください。");
        }

        if (_selectedRegion is null)
        {
            throw new InvalidOperationException("先に監視範囲を指定してください。");
        }

        NotificationType type = GetSelectedNotificationType();
        Rectangle region = _selectedRegion.Value;
        return new AppConfig
        {
            X = region.X,
            Y = region.Y,
            Width = region.Width,
            Height = region.Height,
            TargetText = TargetTextBox.Text.Trim(),
            UseRegex = RegexCheckBox.IsChecked == true,
            CaseSensitive = CaseSensitiveCheckBox.IsChecked == true,
            UpscaleSmallImages = UpscaleCheckBox.IsChecked == true,
            IntervalMs = interval,
            CooldownSeconds = cooldown,
            NotificationType = type,
            WaveFilePath = type == NotificationType.WaveFile
                ? NotificationValueTextBox.Text.Trim()
                : _config.WaveFilePath,
            TtsText = type == NotificationType.TextToSpeech
                ? NotificationValueTextBox.Text
                : _config.TtsText
        };
    }

    private AppConfig ReadConfigFromUiForSave()
    {
        AppConfig saved = new()
        {
            X = _selectedRegion?.X ?? _config.X,
            Y = _selectedRegion?.Y ?? _config.Y,
            Width = _selectedRegion?.Width ?? _config.Width,
            Height = _selectedRegion?.Height ?? _config.Height,
            TargetText = TargetTextBox.Text,
            UseRegex = RegexCheckBox.IsChecked == true,
            CaseSensitive = CaseSensitiveCheckBox.IsChecked == true,
            UpscaleSmallImages = UpscaleCheckBox.IsChecked == true,
            IntervalMs = int.TryParse(IntervalTextBox.Text, out int interval) ? interval : 500,
            CooldownSeconds = int.TryParse(CooldownTextBox.Text, out int cooldown) ? cooldown : 3,
            NotificationType = GetSelectedNotificationType(),
            WaveFilePath = _config.WaveFilePath,
            TtsText = _config.TtsText
        };

        if (saved.NotificationType == NotificationType.WaveFile)
        {
            saved.WaveFilePath = NotificationValueTextBox.Text.Trim();
        }
        else if (saved.NotificationType == NotificationType.TextToSpeech)
        {
            saved.TtsText = NotificationValueTextBox.Text;
        }

        return saved;
    }

    private static void ValidateStartConfig(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.TargetText))
        {
            throw new InvalidOperationException("監視文字列を入力してください。");
        }

        if (config.UseRegex)
        {
            try
            {
                _ = new Regex(config.TargetText);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException($"正規表現が不正です: {ex.Message}", ex);
            }
        }

        if (config.NotificationType == NotificationType.WaveFile &&
            (string.IsNullOrWhiteSpace(config.WaveFilePath) || !File.Exists(config.WaveFilePath)))
        {
            throw new InvalidOperationException("有効なWAVファイルを指定してください。");
        }
    }

    private NotificationType GetSelectedNotificationType()
    {
        string? tag = (NotificationComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        return Enum.TryParse<NotificationType>(tag, out NotificationType type)
            ? type
            : NotificationType.SystemSound;
    }

    private void SelectNotificationType(NotificationType type)
    {
        NotificationComboBox.SelectedIndex = type switch
        {
            NotificationType.WaveFile => 1,
            NotificationType.TextToSpeech => 2,
            _ => 0
        };
    }

    private void UpdateRegionText()
    {
        RegionText.Text = _selectedRegion is { } region
            ? $"X={region.X}, Y={region.Y}, W={region.Width}, H={region.Height} (物理ピクセル)"
            : "未指定";
    }
}
