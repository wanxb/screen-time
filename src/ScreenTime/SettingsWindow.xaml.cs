using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Windows.Input;
using ScreenTime.Models;
using ScreenTime.Services;
using ScreenTime.Storage;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDataObject = System.Windows.DataObject;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace ScreenTime;

public partial class SettingsWindow : Window
{
    private readonly UserSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly ReminderMediaStore _mediaStore;
    private readonly CancellationTokenSource _dialogLifetime = new();
    private readonly LiquidGlassBackdropService _liquidGlassBackdrop;
    private readonly UpdateCheckerService _updateChecker = new();
    private string? _latestUpdateUrl;
    private string? _draftMediaFile;
    private string? _draftMediaName;
    private ReminderOverlayWindow? _preview;
    private bool _importingMedia;
    private bool _saving;
    private TaskCompletionSource? _saveCompletion;

    public SettingsWindow(UserSettings settings, SettingsStore settingsStore, AppDataPaths paths)
    {
        InitializeComponent();
        _settings = settings;
        _settingsStore = settingsStore;
        _mediaStore = new ReminderMediaStore(paths);
        _liquidGlassBackdrop = new LiquidGlassBackdropService(this, LiquidGlassBackdrop);
        SourceInitialized += (_, _) =>
        {
            ThemeService.ApplyWindowTitleBar(this, _settings.ThemeMode);
            ApplyLiquidGlassBackdrop();
        };
        Closing += (_, e) => e.Cancel = _saving;
        Closed += (_, _) =>
        {
            // A cancelled dialog owns only its temporary import. The saved file may still be in use.
            _dialogLifetime.Cancel();
            _dialogLifetime.Dispose();
            ClosePreview();
            DeleteDraftImport();
            _liquidGlassBackdrop.Dispose();
        };
        LoadSettings();
        ConfigureIntegerInput(ReminderIntervalBox);
        ConfigureIntegerInput(BreakDurationBox);
        ConfigureIntegerInput(IdleThresholdBox);
    }

    public bool SettingsSaved { get; private set; }

    private void LoadSettings()
    {
        CurrentVersionText.Text = $"当前版本 v{UpdateCheckerService.CurrentVersion}";
        UpdateStatusText.Text = string.Empty;
        UpdateStatusText.Visibility = Visibility.Collapsed;
        ReminderEnabledBox.IsChecked = _settings.ReminderEnabled;
        AllowCloseBox.IsChecked = _settings.AllowCloseFullscreenReminder;

        TrayAnimationBox.IsChecked = _settings.TrayReminderAnimationEnabled;
        LaunchAtStartupBox.IsChecked = _settings.LaunchAtStartup;
        // Reminder character selection is temporarily hidden in SettingsWindow.xaml.
        ThemeModeBox.SelectedIndex = _settings.ThemeMode switch
        {
            "light" => 1,
            "dark" => 2,
            "liquid_glass" => 3,
            _ => 0
        };
        ReminderIntervalBox.Text = _settings.ReminderIntervalMinutes.ToString();
        BreakDurationBox.Text = _settings.BreakDurationMinutes.ToString();
        IdleThresholdBox.Text = _settings.IdleThresholdSeconds.ToString();
        OverlayOpacitySlider.Value = _settings.OverlayOpacity;
        UpdateOverlayOpacityText();
        _draftMediaFile = _settings.ReminderMediaFile;
        _draftMediaName = _settings.ReminderMediaName;
        MediaSizeSlider.Value = Math.Clamp(_settings.ReminderMediaSizePercent, ReminderMediaStore.MinSizePercent, ReminderMediaStore.MaxSizePercent);
        // Select the persisted value rather than tying existing profiles to the visual order of the menu.
        var entrance = _settings.GetReminderMediaEntrance();
        MediaEntranceBox.SelectedItem = MediaEntranceBox.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, entrance));
        UpdateMediaControls();
    }

    private async void OnImportMediaClick(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入全屏提醒素材",
            Filter = "提醒素材|*.png;*.jpg;*.jpeg;*.gif;*.mp4|图片|*.png;*.jpg;*.jpeg;*.gif|短视频|*.mp4"
        };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }

        _importingMedia = true;
        MediaSettingsPanel.IsEnabled = false;
        MediaFileText.Text = "正在检查素材…";
        ErrorText.Text = string.Empty;
        var cancellation = _dialogLifetime.Token;
        try
        {
            var imported = await _mediaStore.ImportAsync(picker.FileName, cancellation);
            if (cancellation.IsCancellationRequested)
            {
                _mediaStore.Delete(imported);
                return;
            }
            DeleteDraftImport();
            _draftMediaFile = imported;
            _draftMediaName = Path.GetFileName(picker.FileName);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Closing the dialog cancels validation and removes the private copy.
        }
        catch (Exception ex)
        {
            AppLogger.Log(ex, "Unable to import reminder media");
            if (!cancellation.IsCancellationRequested)
            {
                ErrorText.Text = ex is InvalidDataException ? ex.Message : "无法读取素材，请检查文件格式或换一个文件。";
            }
        }
        finally
        {
            _importingMedia = false;
            if (!cancellation.IsCancellationRequested)
            {
                MediaSettingsPanel.IsEnabled = true;
                UpdateMediaControls();
            }
        }
    }

    private void OnResetMediaClick(object sender, RoutedEventArgs e)
    {
        DeleteDraftImport();
        _draftMediaFile = null;
        _draftMediaName = null;
        UpdateMediaControls();
    }

    private void OnMediaSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MediaSizeText is not null)
        {
            MediaSizeText.Text = $"{e.NewValue:0}%";
        }
    }

    private void UpdateMediaControls()
    {
        var available = _mediaStore.Resolve(_draftMediaFile) is not null;
        MediaFileText.Text = available ? _draftMediaName ?? "自定义素材" : _draftMediaFile is null ? "默认提醒形象" : "素材丢失，当前使用默认形象";
        MediaFileText.ToolTip = MediaFileText.Text;
        MediaSizeSlider.IsEnabled = available;
        MediaEntranceBox.IsEnabled = available;
        ResetMediaButton.IsEnabled = _draftMediaFile is not null;
        MediaSizeText.Text = $"{MediaSizeSlider.Value:0}%";
    }

    private void DeleteDraftImport()
    {
        if (_draftMediaFile != _settings.ReminderMediaFile)
        {
            _mediaStore.Delete(_draftMediaFile);
        }
    }

    private void OnPreviewMediaClick(object sender, RoutedEventArgs e)
    {
        if (_preview is not null)
        {
            _preview.Activate();
            return;
        }
        // Preview shares the overlay renderer but uses a short countdown and never acquires the global keyboard hook.
        var draft = _settings.CreateDraft();
        ApplyMediaSettings(draft);
        draft.AllowCloseFullscreenReminder = AllowCloseBox.IsChecked == true;
        draft.OverlayOpacity = OverlayOpacitySlider.Value;
        var preview = new ReminderOverlayWindow(draft, _mediaStore, preview: true);
        _preview = preview;
        preview.Closed += (_, _) => _preview = null;
        preview.Show();
    }

    internal void ClosePreview() => _preview?.ForceClose();

    internal async Task CloseForExitAsync()
    {
        // A draft can be replacing settings.json when the tray requests exit.
        if (_saveCompletion is { } save)
        {
            await save.Task;
        }
        if (IsVisible)
        {
            Close();
        }
    }

    private void ApplyMediaSettings(UserSettings settings)
    {
        settings.ReminderMediaFile = _draftMediaFile;
        settings.ReminderMediaName = _draftMediaName;
        settings.ReminderMediaSizePercent = (int)MediaSizeSlider.Value;
        var entrance = (ReminderMediaEntrance)((ComboBoxItem)MediaEntranceBox.SelectedItem).Tag;
        settings.ReminderMediaEntranceDirection = entrance;
        settings.ReminderMediaFromRight = entrance == ReminderMediaEntrance.Right;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnTitleBarMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnOverlayOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateOverlayOpacityText();
    }

    private void UpdateOverlayOpacityText()
    {
        if (OverlayOpacityValueText is null)
        {
            return;
        }

        OverlayOpacityValueText.Text = $"{Math.Round(OverlayOpacitySlider.Value * 100):0}%";
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        _latestUpdateUrl = null;
        UpdateStatusText.Text = "正在检查更新...";
        UpdateStatusText.Visibility = Visibility.Visible;

        try
        {
            var result = await _updateChecker.CheckLatestAsync();
            if (result.HasUpdate)
            {
                _latestUpdateUrl = result.UpdateUrl;
                UpdateStatusText.Text = $"发现新版本 {result.LatestTagName}，当前版本 v{result.CurrentVersion}。";
                DownloadUpdateButton.Visibility = string.IsNullOrWhiteSpace(_latestUpdateUrl)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                return;
            }

            UpdateStatusText.Text = $"当前已是最新版本 v{result.CurrentVersion}。";
        }
        catch (Exception ex)
        {
            AppLogger.Log(ex, "Failed to check for updates");
            UpdateStatusText.Text = "检查更新失败，请稍后重试。";
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void OnDownloadUpdateClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_latestUpdateUrl))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(_latestUpdateUrl)
        {
            UseShellExecute = true
        });
    }

    private void ApplyLiquidGlassBackdrop()
    {
        if (ThemeService.IsLiquidGlassMode(_settings.ThemeMode))
        {
            _liquidGlassBackdrop.Start();
            return;
        }

        _liquidGlassBackdrop.Stop();
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_saving || _importingMedia)
        {
            return;
        }
        ErrorText.Text = string.Empty;

        if (!TryParseInt(ReminderIntervalBox.Text, 1, 240, out var reminderInterval))
        {
            ErrorText.Text = "提醒间隔必须是 1 到 240 分钟之间的整数。";
            return;
        }

        if (!TryParseInt(BreakDurationBox.Text, 1, 60, out var breakDuration))
        {
            ErrorText.Text = "休息时长必须是 1 到 60 分钟之间的整数。";
            return;
        }

        if (!TryParseInt(IdleThresholdBox.Text, 10, 3600, out var idleThreshold))
        {
            ErrorText.Text = "空闲阈值必须是 10 到 3600 秒之间的整数。";
            return;
        }

        var previousMedia = _settings.ReminderMediaFile;
        var draft = _settings.CreateDraft();
        ApplyEditedSettings(draft);
        _saving = true;
        var saveCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _saveCompletion = saveCompletion;
        IsEnabled = false;
        try
        {
            // Persist the new file reference before retiring the old copy or updating the live timer settings.
            await _settingsStore.SaveAsync(draft);
            ApplyEditedSettings(_settings);
            ClosePreview();
            if (previousMedia != _settings.ReminderMediaFile)
            {
                _mediaStore.Delete(previousMedia);
            }
            SettingsSaved = true;
        }
        catch (Exception ex)
        {
            AppLogger.Log(ex, "Saving settings failed");
            ErrorText.Text = $"设置保存失败：{ex.Message}";
            return;
        }
        finally
        {
            IsEnabled = true;
            _saving = false;
            _saveCompletion = null;
            saveCompletion.SetResult();
        }
        Close();

        void ApplyEditedSettings(UserSettings settings)
        {
            settings.ReminderEnabled = ReminderEnabledBox.IsChecked == true;
            settings.AllowCloseFullscreenReminder = AllowCloseBox.IsChecked == true;
            settings.TrayReminderAnimationEnabled = TrayAnimationBox.IsChecked == true;
            settings.LaunchAtStartup = LaunchAtStartupBox.IsChecked == true;
            settings.ThemeMode = ((ComboBoxItem)ThemeModeBox.SelectedItem).Tag?.ToString() ?? "system";
            settings.ReminderIntervalMinutes = reminderInterval;
            settings.BreakDurationMinutes = breakDuration;
            settings.IdleThresholdSeconds = idleThreshold;
            settings.OverlayOpacity = OverlayOpacitySlider.Value;
            ApplyMediaSettings(settings);
        }
    }

    private static bool TryParseInt(string value, int min, int max, out int parsed)
    {
        return int.TryParse(value, out parsed) && parsed >= min && parsed <= max;
    }

    private static void ConfigureIntegerInput(WpfTextBox textBox)
    {
        textBox.PreviewTextInput += OnIntegerPreviewTextInput;
        textBox.PreviewKeyDown += OnIntegerPreviewKeyDown;
        WpfDataObject.AddPastingHandler(textBox, OnIntegerPaste);
    }

    private static void OnIntegerPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not WpfTextBox textBox)
        {
            e.Handled = true;
            return;
        }

        e.Handled = !WouldRemainInteger(textBox, e.Text);
    }

    private static void OnIntegerPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            e.Handled = true;
        }
    }

    private static void OnIntegerPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not WpfTextBox textBox
            || !e.DataObject.GetDataPresent(WpfDataFormats.Text)
            || e.DataObject.GetData(WpfDataFormats.Text) is not string pastedText
            || !WouldRemainInteger(textBox, pastedText))
        {
            e.CancelCommand();
        }
    }

    private static bool WouldRemainInteger(WpfTextBox textBox, string input)
    {
        var proposed = textBox.Text.Remove(textBox.SelectionStart, textBox.SelectionLength)
            .Insert(textBox.SelectionStart, input);

        return proposed.All(char.IsAsciiDigit);
    }
}
