using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ScreenTextNotifier.Models;
using ScreenTextNotifier.Services;

namespace ScreenTextNotifier.Views;

public partial class MainWindow : Window
{
    private const int MaxLogItems = 50;
    private readonly ConfigManager _configManager = new();
    private readonly OcrService _ocr;
    private readonly NotificationService _notifications = new();
    private readonly MonitorWorker _worker;
    private readonly List<MonitorRuleConfig> _rules = [];
    private int _selectedRuleIndex = -1;
    private NotificationType _editorNotificationType = NotificationType.SystemSound;
    private Rectangle? _selectedRegion;
    private bool _upscaleSmallImages = true;
    private int _intervalMs = 500;
    private int _cooldownSeconds = 3;
    private OcrExecutionProvider _ocrExecutionProvider = OcrExecutionProvider.Auto;
    private string _ttsVoice = string.Empty;
    private bool _loadingRule;
    private bool _closing;
    private bool _closed;

    public MainWindow()
    {
        string? configLoadError = null;
        AppConfig config = new();
        try
        {
            config = _configManager.Load();
            _rules.AddRange(config.Rules);
            _selectedRegion = config.Width > 0 && config.Height > 0
                ? new Rectangle(config.X, config.Y, config.Width, config.Height)
                : null;
            _upscaleSmallImages = config.UpscaleSmallImages;
            _intervalMs = config.IntervalMs;
            _cooldownSeconds = config.CooldownSeconds;
            _ocrExecutionProvider = config.OcrExecutionProvider;
            _ttsVoice = config.TtsVoice;
        }
        catch (Exception ex)
        {
            configLoadError = ex.Message;
        }

        InitializeComponent();
        InitializeVoiceOptions();
        _ocr = new OcrService(_ocrExecutionProvider);
        _worker = new MonitorWorker(_ocr, _notifications);
        _worker.Progress += Worker_Progress;
        _worker.Error += Worker_Error;

        if (_rules.Count == 0)
        {
            _rules.Add(CreateRule("設定 1"));
        }

        RefreshRuleList(0);
        if (!_ocr.IsAvailable)
        {
            StartStopButton.IsEnabled = false;
            StatusText.Text = $"OCRエンジンを初期化できません: {_ocr.InitializationError}";
        }
        else if (configLoadError is not null)
        {
            StatusText.Text = $"設定の読み込みに失敗しました: {configLoadError}";
        }
        else
        {
            StatusText.Text = $"待機中 (OCR: {_ocr.ActiveExecutionProvider})";
        }
    }

    private void AddRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_rules.Count >= ConfigManager.MaxRules)
        {
            MessageBox.Show(
                $"登録できる設定は最大{ConfigManager.MaxRules}件です。",
                "ScreenTextNotifier",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        SaveCurrentEditor(false);
        string name = GetNextRuleName();
        _rules.Add(CreateRule(name));
        RefreshRuleList(_rules.Count - 1);
        StatusText.Text = $"{name} を追加しました。";
    }

    private void RemoveRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRuleIndex < 0 || _rules.Count == 1)
        {
            return;
        }

        string name = _rules[_selectedRuleIndex].Name;
        int newIndex = Math.Min(_selectedRuleIndex, _rules.Count - 2);
        _rules.RemoveAt(_selectedRuleIndex);
        _selectedRuleIndex = -1;
        RefreshRuleList(newIndex);
        StatusText.Text = $"{name} を削除しました。";
    }

    private void RuleListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingRule)
        {
            return;
        }

        int newIndex = RuleListBox.SelectedIndex;
        if (newIndex < 0 || newIndex == _selectedRuleIndex)
        {
            return;
        }

        SaveCurrentEditor(false);
        LoadRuleIntoEditor(newIndex);
    }

    private void SelectRegionButton_Click(object sender, RoutedEventArgs e)
    {
        var selector = new RegionSelectorWindow
        {
            Owner = this
        };
        if (selector.ShowDialog() == true && selector.SelectedRegion.HasValue)
        {
            _selectedRegion = selector.SelectedRegion.Value;
            UpdateRegionText();
            StatusText.Text = "監視範囲を選択しました。";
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
            SaveCurrentEditor(true);
            ValidateStartConfig(_rules);
            RefreshRuleList(_selectedRuleIndex);
            _worker.Start(ReadAppConfig());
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

    private void NotificationComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        NotificationType type = GetSelectedNotificationType();
        if (!_loadingRule &&
            _selectedRuleIndex >= 0 &&
            type != _editorNotificationType)
        {
            MonitorRuleConfig rule = _rules[_selectedRuleIndex];
            if (_editorNotificationType == NotificationType.WaveFile)
            {
                rule.WaveFilePath = NotificationValueTextBox.Text.Trim();
            }
            else if (_editorNotificationType == NotificationType.TextToSpeech)
            {
                rule.TtsText = NotificationValueTextBox.Text;
            }

            NotificationValueTextBox.Text = type switch
            {
                NotificationType.WaveFile => rule.WaveFilePath,
                NotificationType.TextToSpeech => rule.TtsText,
                _ => string.Empty
            };
            _editorNotificationType = type;
        }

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
                NotificationHintText.Text =
                    "読み上げ文です。{text} はOCRで認識した文字列に置換されます。";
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
                "テスト",
                GetSelectedNotificationType() == NotificationType.TextToSpeech
                    ? GetSelectedTtsVoice()
                    : string.Empty);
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

            MonitorRuleConfig? selectedRule =
                _selectedRuleIndex >= 0 && _selectedRuleIndex < _rules.Count
                    ? _rules[_selectedRuleIndex]
                    : null;
            if (selectedRule?.Id == e.RuleId)
            {
                PreviewImage.Source = e.Preview;
                RecognizedTextBlock.Text = string.IsNullOrEmpty(e.RecognizedText)
                    ? "(文字列なし)"
                    : e.RecognizedText;
            }

            if (e.WasDetected)
            {
                DetectionLogListBox.Items.Insert(
                    0,
                    $"[{DateTime.Now:HH:mm:ss}] {e.RuleName}: \"{e.RecognizedText}\"");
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

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closing)
        {
            e.Cancel = true;
            return;
        }

        _closing = true;
        e.Cancel = true;
        try
        {
            await StopMonitoringAsync();
            SaveCurrentEditor(false);
            _configManager.Save(ReadAppConfig(requireRegion: false));
            _notifications.Dispose();
            _ocr.Dispose();
            if (_closed)
            {
                return;
            }

            Closing -= Window_Closing;
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _closing = false;
            MessageBox.Show(
                $"終了処理に失敗しました。\n\n{ex}",
                "ScreenTextNotifier",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void Window_Closed(object sender, EventArgs e)
    {
        _closed = true;
        _worker.Progress -= Worker_Progress;
        _worker.Error -= Worker_Error;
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
        RuleListBox.IsEnabled = !running;
        AddRuleButton.IsEnabled = !running && _rules.Count < ConfigManager.MaxRules;
        RemoveRuleButton.IsEnabled = !running && _rules.Count > 1;
        SelectRegionButton.IsEnabled = !running;
        RuleNameTextBox.IsEnabled = !running;
        TargetTextBox.IsEnabled = !running;
        RegexCheckBox.IsEnabled = !running;
        CaseSensitiveCheckBox.IsEnabled = !running;
        UpscaleCheckBox.IsEnabled = !running;
        IntervalTextBox.IsEnabled = !running;
        ExecutionProviderComboBox.IsEnabled = !running;
        CooldownTextBox.IsEnabled = !running;
        NotificationComboBox.IsEnabled = !running;
        NotificationValueTextBox.IsEnabled =
            !running && GetSelectedNotificationType() != NotificationType.SystemSound;
        BrowseButton.IsEnabled =
            !running && GetSelectedNotificationType() == NotificationType.WaveFile;
        TtsVoiceComboBox.IsEnabled = !running;
        StatusText.Text = status ?? (running ? "監視中..." : "待機中");
    }

    private void RefreshRuleList(int selectedIndex)
    {
        _loadingRule = true;
        RuleListBox.Items.Clear();
        foreach (MonitorRuleConfig rule in _rules)
        {
            RuleListBox.Items.Add(rule.Name);
        }

        _selectedRuleIndex = Math.Clamp(selectedIndex, 0, _rules.Count - 1);
        RuleListBox.SelectedIndex = _selectedRuleIndex;
        LoadSelectedRule();
        _loadingRule = false;
        AddRuleButton.IsEnabled = !_worker.IsRunning &&
            _rules.Count < ConfigManager.MaxRules;
        RemoveRuleButton.IsEnabled = !_worker.IsRunning && _rules.Count > 1;
    }

    private void LoadRuleIntoEditor(int index)
    {
        _loadingRule = true;
        _selectedRuleIndex = index;
        LoadSelectedRule();
        _loadingRule = false;
    }

    private void LoadSelectedRule()
    {
        MonitorRuleConfig rule = _rules[_selectedRuleIndex];
        RuleNameTextBox.Text = rule.Name;
        TargetTextBox.Text = rule.TargetText;
        RegexCheckBox.IsChecked = rule.UseRegex;
        CaseSensitiveCheckBox.IsChecked = rule.CaseSensitive;
        UpscaleCheckBox.IsChecked = _upscaleSmallImages;
        IntervalTextBox.Text = _intervalMs.ToString();
        CooldownTextBox.Text = _cooldownSeconds.ToString();
        _editorNotificationType = rule.NotificationType;
        SelectNotificationType(rule.NotificationType);
        NotificationValueTextBox.Text =
            rule.NotificationType == NotificationType.TextToSpeech
                ? rule.TtsText
                : rule.WaveFilePath;
        UpdateRegionText();
        NotificationComboBox_SelectionChanged(
            NotificationComboBox,
            new SelectionChangedEventArgs(
                ComboBox.SelectionChangedEvent,
                Array.Empty<object>(),
                Array.Empty<object>()));
        PreviewImage.Source = null;
        RecognizedTextBlock.Text = "-";
        SelectExecutionProvider(_ocrExecutionProvider);
        SelectTtsVoice(_ttsVoice);
    }

    private void SaveCurrentEditor(bool validateNumbers)
    {
        if (_selectedRuleIndex < 0 || _selectedRuleIndex >= _rules.Count)
        {
            return;
        }

        MonitorRuleConfig rule = _rules[_selectedRuleIndex];
        bool intervalValid = int.TryParse(IntervalTextBox.Text, out int interval);
        bool cooldownValid = int.TryParse(CooldownTextBox.Text, out int cooldown);
        if (validateNumbers &&
            (!intervalValid || interval < 100 || !cooldownValid || cooldown is < 0 or > 60))
        {
            throw new FormatException("監視間隔またはクールダウンの値が不正です。");
        }

        rule.Name = string.IsNullOrWhiteSpace(RuleNameTextBox.Text)
            ? $"設定 {_selectedRuleIndex + 1}"
            : RuleNameTextBox.Text.Trim();
        rule.TargetText = TargetTextBox.Text.Trim();
        rule.UseRegex = RegexCheckBox.IsChecked == true;
        rule.CaseSensitive = CaseSensitiveCheckBox.IsChecked == true;
        _upscaleSmallImages = UpscaleCheckBox.IsChecked == true;
        _intervalMs = intervalValid ? Math.Max(100, interval) : _intervalMs;
        _ocrExecutionProvider = GetSelectedExecutionProvider();
        _ttsVoice = GetSelectedTtsVoice();
        _cooldownSeconds =
            cooldownValid ? Math.Clamp(cooldown, 0, 60) : _cooldownSeconds;
        rule.NotificationType = GetSelectedNotificationType();
        if (rule.NotificationType == NotificationType.WaveFile)
        {
            rule.WaveFilePath = NotificationValueTextBox.Text.Trim();
        }
        else if (rule.NotificationType == NotificationType.TextToSpeech)
        {
            rule.TtsText = NotificationValueTextBox.Text;
        }

    }

    private static void ValidateStartConfig(IReadOnlyList<MonitorRuleConfig> rules)
    {
        if (rules.Count is < 1 or > ConfigManager.MaxRules)
        {
            throw new InvalidOperationException(
                $"設定は1件以上{ConfigManager.MaxRules}件以下で登録してください。");
        }

        for (int index = 0; index < rules.Count; index++)
        {
            MonitorRuleConfig rule = rules[index];
            if (string.IsNullOrWhiteSpace(rule.TargetText))
            {
                throw new InvalidOperationException(
                    $"「{rule.Name}」の監視文字列を入力してください。");
            }

            if (rule.UseRegex)
            {
                try
                {
                    _ = new Regex(
                        rule.TargetText,
                        rule.CaseSensitive
                            ? RegexOptions.None
                            : RegexOptions.IgnoreCase);
                }
                catch (ArgumentException ex)
                {
                    throw new InvalidOperationException(
                        $"「{rule.Name}」の正規表現が不正です: {ex.Message}",
                        ex);
                }
            }

            if (rule.NotificationType == NotificationType.WaveFile &&
                (string.IsNullOrWhiteSpace(rule.WaveFilePath) ||
                 !File.Exists(rule.WaveFilePath)))
            {
                throw new InvalidOperationException(
                    $"「{rule.Name}」に有効なWAVファイルを指定してください。");
            }
        }
    }

    private MonitorRuleConfig CreateRule(string name) => new()
    {
        Name = name,
        NotificationType = NotificationType.SystemSound,
        TtsText = "検知しました。{text}"
    };

    private AppConfig ReadAppConfig(bool requireRegion = true)
    {
        Rectangle? selectedRegion = _selectedRegion;
        if (requireRegion && !selectedRegion.HasValue)
        {
            throw new InvalidOperationException("先に監視範囲を指定してください。");
        }

        return new AppConfig
        {
            X = selectedRegion?.X ?? 0,
            Y = selectedRegion?.Y ?? 0,
            Width = selectedRegion?.Width ?? 0,
            Height = selectedRegion?.Height ?? 0,
            UpscaleSmallImages = _upscaleSmallImages,
            IntervalMs = _intervalMs,
            CooldownSeconds = _cooldownSeconds,
            OcrExecutionProvider = _ocrExecutionProvider,
            TtsVoice = _ttsVoice,
            Rules = _rules
        };
    }

    private string GetNextRuleName()
    {
        HashSet<string> names = _rules
            .Select(rule => rule.Name)
            .ToHashSet(StringComparer.Ordinal);
        for (int number = 1; number <= ConfigManager.MaxRules; number++)
        {
            string candidate = $"設定 {number}";
            if (!names.Contains(candidate))
            {
                return candidate;
            }
        }

        return $"設定 {_rules.Count + 1}";
    }

    private NotificationType GetSelectedNotificationType()
    {
        string? tag = (NotificationComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        return Enum.TryParse<NotificationType>(tag, out NotificationType type)
            ? type
            : NotificationType.SystemSound;
    }

    private OcrExecutionProvider GetSelectedExecutionProvider()
    {
        string? tag =
            (ExecutionProviderComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        return Enum.TryParse<OcrExecutionProvider>(tag, out OcrExecutionProvider provider)
            ? provider
            : OcrExecutionProvider.Auto;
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

    private void SelectExecutionProvider(OcrExecutionProvider provider)
    {
        ExecutionProviderComboBox.SelectedIndex = provider switch
        {
            OcrExecutionProvider.DirectML => 1,
            OcrExecutionProvider.Rocm => 2,
            OcrExecutionProvider.Cpu => 3,
            _ => 0
        };
    }

    private void InitializeVoiceOptions()
    {
        List<VoiceOption> options =
        [
            new VoiceOption(string.Empty, "既定 (システム標準)")
        ];
        options.AddRange(_notifications.GetAvailableVoices());
        TtsVoiceComboBox.ItemsSource = options;
        TtsVoiceComboBox.SelectedIndex = 0;
    }

    private string GetSelectedTtsVoice() =>
        TtsVoiceComboBox.SelectedValue as string ?? string.Empty;

    private void SelectTtsVoice(string voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName))
        {
            TtsVoiceComboBox.SelectedIndex = 0;
            return;
        }

        TtsVoiceComboBox.SelectedValue = voiceName;
        if (TtsVoiceComboBox.SelectedIndex < 0)
        {
            TtsVoiceComboBox.SelectedIndex = 0;
        }
    }

    private void UpdateRegionText()
    {
        RegionText.Text = _selectedRegion is { } region
            ? $"X={region.X}, Y={region.Y}, W={region.Width}, H={region.Height} (物理ピクセル)"
            : "未指定";
    }
}
