using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AparatDownloader.App.Controls;
using AparatDownloader.App.Localization;
using AparatDownloader.App.Themes;
using AparatDownloader.Core.Engine;
using AparatDownloader.Core.Extraction;
using AparatDownloader.Core.Models;
using AparatDownloader.Core.Parsing;
using AparatDownloader.Core.Services;
using Microsoft.Win32;

namespace AparatDownloader.App;

public sealed class QueueRowViewModel : INotifyPropertyChanged
{
    public PlaylistItemViewModelState Model { get; }

    public QueueRowViewModel(PlaylistItemViewModelState model) => Model = model;

    public bool IsSelected
    {
        get => Model.IsSelected;
        set { Model.IsSelected = value; OnPropertyChanged(); }
    }

    public int OrderIndex => Model.OrderIndex;
    public string Title => Model.Title;
    public string SelectedQuality => Model.SelectedQuality ?? "-";
    public string StatusText => Model.Status.ToString();
    public string PercentText => $"{Model.ProgressPercent:F1}%";
    public string SizeText => Model.TotalBytes is > 0
        ? $"{VideoQualityOption.FormatBytes(Model.DownloadedBytes)} / {VideoQualityOption.FormatBytes(Model.TotalBytes.Value)}"
        : VideoQualityOption.FormatBytes(Model.DownloadedBytes);
    public string SpeedText => Model.SpeedBytesPerSec > 0
        ? $"{VideoQualityOption.FormatBytes((long)Model.SpeedBytesPerSec)}/s"
        : "-";

    public void Refresh()
    {
        OnPropertyChanged(nameof(SelectedQuality));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SpeedText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private readonly AppLogger _logger = new();
    private readonly SettingsService _settingsService = new();
    private readonly AparatExtractor _extractor;
    private readonly ResumableDownloadEngine _engine;
    private readonly PlaylistQueueManager _queueManager;
    private AppSettings _settings;

    private readonly ObservableCollection<QueueRowViewModel> _rows = new();
    private ParsedAparatUrl? _lastParsed;
    private VideoMetadata? _currentVideo;
    private PlaylistMetadata? _currentPlaylist;
    private CancellationTokenSource? _activeDownloadCts;
    private bool _isPaused;

    public ICommand AnalyzeShortcutCommand { get; }

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        _extractor = new AparatExtractor(new HttpAparatMetadataTransport(), _logger);
        _engine = new ResumableDownloadEngine(null, _logger);
        _queueManager = new PlaylistQueueManager(_extractor, _engine, _logger);

        _settings = _settingsService.Load();
        DestinationTextBox.Text = _settings.DefaultDownloadDirectory;
        Strings.Current.IsPersian = _settings.Language != "EN";
        ThemeManager.ApplyTheme(_settings.Theme == "MidnightNavyDark");
        ThemeBtn.Content = ThemeManager.IsDark ? "Light" : "Dark";
        ApplyFontSize(_settings.BaseFontSize);
        ApplyFontFamilyByKey(_settings.FontFamily);

        QueueGrid.ItemsSource = _rows;
        AnalyzeShortcutCommand = new RelayCommand(() => Analyze_Click(this, new RoutedEventArgs()));
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        _activeDownloadCts?.Cancel();
        _settingsService.Save(_settings);
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        string rawUrl = UrlTextBox.Text.Trim();
        ParsedAparatUrl parsed = AparatUrlParser.Parse(rawUrl);

        if (parsed.Kind == AparatUrlKind.Invalid || parsed.Kind == AparatUrlKind.Unsupported)
        {
            ShowToast(parsed.ErrorReason ?? "آدرس نامعتبر است.");
            SEMessageBox.ShowInfo(this, "خطای آدرس — Invalid URL", parsed.ErrorReason ?? "لینک واردشده معتبر نیست.");
            return;
        }

        _lastParsed = parsed;
        _currentVideo = null;
        _currentPlaylist = null;
        _rows.Clear();
        QualityComboBox.Items.Clear();

        AnalyzeButton.IsEnabled = false;
        MediaSummaryTitle.Text = Strings.Current.StatusAnalyzing;
        MediaSummaryDetail.Text = parsed.NormalizedUrl;
        FooterStatusText.Text = "Analyzing...";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            if (parsed.Kind == AparatUrlKind.Video && parsed.VideoHash is not null)
            {
                MediaSummaryTitle.Text = Strings.Current.StatusQualities;
                VideoMetadata meta = await _extractor.ExtractVideoAsync(parsed.VideoHash, probeSizes: true, cts.Token);
                _currentVideo = meta;

                foreach (VideoQualityOption q in meta.Qualities)
                {
                    QualityComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = $"{q.Label}  |  {q.Format} ({q.Codec})  |  {q.DisplaySize}",
                        Tag = q
                    });
                }
                SelectPreferredQuality();

                var itemState = new PlaylistItemViewModelState
                {
                    OrderIndex = 1,
                    VideoHash = meta.VideoHash,
                    Title = meta.Title,
                    VideoUrl = parsed.NormalizedUrl,
                    DurationSeconds = meta.DurationSeconds,
                    ResolvedMetadata = meta,
                    Status = DownloadStatus.Ready
                };
                _rows.Add(new QueueRowViewModel(itemState));

                MediaSummaryTitle.Text = meta.Title;
                MediaSummaryDetail.Text = $"مدت زمان — {meta.FormattedDuration}  |  تعداد کیفیت — {meta.Qualities.Count}";
                FooterStatusText.Text = "Ready";
                ShowToast("تحلیل ویدیو با موفقیت انجام شد.");
            }
            else if (parsed.Kind == AparatUrlKind.Playlist && parsed.PlaylistId is not null)
            {
                PlaylistMetadata pl = await _extractor.ExtractPlaylistAsync(parsed.PlaylistId, cts.Token);
                _currentPlaylist = pl;

                foreach (string qLabel in new[] { "1080p", "720p", "480p", "360p", "240p" })
                {
                    QualityComboBox.Items.Add(new ComboBoxItem { Content = qLabel, Tag = qLabel });
                }
                SelectPreferredQualityByLabel(_settings.PreferredQuality);

                foreach (PlaylistVideoStub stub in pl.Items)
                {
                    _rows.Add(new QueueRowViewModel(new PlaylistItemViewModelState
                    {
                        OrderIndex = stub.Index,
                        VideoHash = stub.VideoHash,
                        Title = stub.Title,
                        VideoUrl = stub.VideoUrl,
                        DurationSeconds = stub.DurationSeconds,
                        Status = DownloadStatus.Pending
                    }));
                }

                MediaSummaryTitle.Text = pl.Title;
                MediaSummaryDetail.Text = $"تعداد کل ویدیوها — {pl.TotalCount}  |  حالت دانلود: ترتیبی تک‌به‌تک";
                OverallStatsText.Text = $"0 / {pl.TotalCount}";
                FooterStatusText.Text = $"Playlist ready ({pl.TotalCount} videos)";
                ShowToast($"پلی‌لیست با {pl.TotalCount} ویدیو شناسایی شد.");
            }
        }
        catch (AparatExtractionException ex)
        {
            MediaSummaryTitle.Text = "خطا در تحلیل لینک";
            MediaSummaryDetail.Text = ex.UserMessage;
            FooterStatusText.Text = "Failed";
            SEMessageBox.ShowInfo(this, "خطای استخراج — Extraction Error", ex.UserMessage);
        }
        catch (Exception ex)
        {
            _logger.Error("UI", "Analyze failed", ex);
            MediaSummaryTitle.Text = "خطا در اتصال";
            MediaSummaryDetail.Text = ex.Message;
            FooterStatusText.Text = "Failed";
            SEMessageBox.ShowInfo(this, "خطا — Error", $"امکان دریافت اطلاعات وجود نداشت:\n{ex.Message}");
        }
        finally
        {
            AnalyzeButton.IsEnabled = true;
        }
    }

    private async void StartDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            ShowToast("ابتدا یک لینک معتبر آپارات را تحلیل کنید.");
            return;
        }

        string destDir = DestinationTextBox.Text.Trim();
        try
        {
            destDir = DestinationManager.EnsureDirectory(destDir);
            if (_currentPlaylist is not null && _settings.AutoCreatePlaylistFolder)
            {
                string plFolder = DestinationManager.SanitizeFileName(_currentPlaylist.Title);
                destDir = DestinationManager.EnsureDirectory(Path.Combine(destDir, plFolder));
            }
        }
        catch (DestinationException dex)
        {
            SEMessageBox.ShowInfo(this, "خطای پوشه مقصد — Destination Error", dex.UserMessage);
            return;
        }

        string preferredQuality = GetSelectedQualityLabel();
        _isPaused = false;
        _activeDownloadCts = new CancellationTokenSource();
        SetDownloadButtonsState(running: true, paused: false);

        try
        {
            var itemList = _rows.Select(r => r.Model).ToList();
            await _queueManager.RunQueueSequentialAsync(
                itemList,
                destDir,
                preferredQuality,
                _settings,
                onQualityUnavailable: (item, meta, nextBest) =>
                {
                    QualityFallbackDecision decision = QualityFallbackDecision.SkipItem;
                    Dispatcher.Invoke(() =>
                    {
                        decision = SEMessageBox.ShowPlaylistFallbackPrompt(this, meta.Title, preferredQuality, nextBest.Label);
                    });
                    return decision;
                },
                onItemUpdated: item =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        QueueRowViewModel? row = _rows.FirstOrDefault(r => r.Model == item);
                        row?.Refresh();
                        CurrentProgressBar.Value = item.ProgressPercent;
                        string etaStr = item.TotalBytes is > 0 && item.SpeedBytesPerSec > 100
                            ? $" | ETA: {TimeSpan.FromSeconds(Math.Max(0, (item.TotalBytes.Value - item.DownloadedBytes) / item.SpeedBytesPerSec)):mm\\:ss}"
                            : "";
                        CurrentStatsText.Text = $"{item.ProgressPercent:F1}% ({VideoQualityOption.FormatBytes((long)item.SpeedBytesPerSec)}/s{etaStr})";
                        FooterStatusText.Text = $"{item.Status}: {item.Title}";
                    });
                },
                onQueueProgress: q =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        OverallProgressBar.Value = q.OverallPercent;
                        OverallStatsText.Text = $"{q.CompletedCount} / {q.TotalSelectedCount} (Failed: {q.FailedCount})";
                    });
                },
                onFileCollision: path =>
                {
                    FilenameCollisionPolicy chosen = FilenameCollisionPolicy.AutoRename;
                    Dispatcher.Invoke(() =>
                    {
                        SEMessageChoice c = SEMessageBox.ShowCollisionPrompt(this, path);
                        chosen = c switch
                        {
                            SEMessageChoice.Overwrite => FilenameCollisionPolicy.Overwrite,
                            SEMessageChoice.Skip => FilenameCollisionPolicy.Skip,
                            _ => FilenameCollisionPolicy.AutoRename
                        };
                    });
                    return chosen;
                },
                _activeDownloadCts.Token);

            ShowToast("عملیات صف دانلود به پایان رسید.");
            FooterStatusText.Text = "Completed";
        }
        catch (OperationCanceledException)
        {
            ShowToast(_isPaused ? "دانلود متوقف شد و وضعیت برای ادامه ذخیره گردید." : "دانلود لغو شد.");
            FooterStatusText.Text = _isPaused ? "Paused" : "Cancelled";
        }
        catch (Exception ex)
        {
            _logger.Error("Download", "Queue execution error", ex);
            SEMessageBox.ShowInfo(this, "خطای دانلود — Download Error", ex.Message);
        }
        finally
        {
            bool hasFailed = _rows.Any(r => r.Model.Status == DownloadStatus.Failed);
            SetDownloadButtonsState(running: false, paused: _isPaused, hasFailed: hasFailed);
        }
    }

    private void PauseDownload_Click(object sender, RoutedEventArgs e)
    {
        _isPaused = true;
        _activeDownloadCts?.Cancel();
        SetDownloadButtonsState(running: false, paused: true, hasFailed: _rows.Any(r => r.Model.Status == DownloadStatus.Failed));
    }

    private void ResumeDownload_Click(object sender, RoutedEventArgs e)
    {
        StartDownload_Click(sender, e);
    }

    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        _isPaused = false;
        _activeDownloadCts?.Cancel();
        foreach (QueueRowViewModel r in _rows)
        {
            if (r.Model.Status != DownloadStatus.Completed)
            {
                r.Model.Status = DownloadStatus.Cancelled;
                r.Refresh();
            }
        }
        SetDownloadButtonsState(running: false, paused: false, hasFailed: _rows.Any(r => r.Model.Status == DownloadStatus.Failed));
    }

    private void RetryFailed_Click(object sender, RoutedEventArgs e)
    {
        foreach (QueueRowViewModel r in _rows)
        {
            if (r.Model.Status == DownloadStatus.Failed || r.Model.Status == DownloadStatus.Paused)
            {
                r.Model.Status = DownloadStatus.Pending;
                r.Model.ErrorMessage = null;
                r.Refresh();
            }
        }
        StartDownload_Click(sender, e);
    }

    private void SetDownloadButtonsState(bool running, bool paused, bool hasFailed = false)
    {
        StartBtn.IsEnabled = !running && !paused;
        PauseBtn.IsEnabled = running;
        ResumeBtn.IsEnabled = !running && paused;
        CancelBtn.IsEnabled = running || paused;
        RetryFailedBtn.IsEnabled = !running && hasFailed;
    }

    private string GetSelectedQualityLabel()
    {
        if (QualityComboBox.SelectedItem is ComboBoxItem item)
        {
            if (item.Tag is VideoQualityOption opt) return opt.Label;
            if (item.Tag is string s) return s;
        }
        return _settings.PreferredQuality;
    }

    private void SelectPreferredQuality()
    {
        for (int i = 0; i < QualityComboBox.Items.Count; i++)
        {
            if (QualityComboBox.Items[i] is ComboBoxItem ci && ci.Tag is VideoQualityOption opt &&
                string.Equals(opt.Label, _settings.PreferredQuality, StringComparison.OrdinalIgnoreCase))
            {
                QualityComboBox.SelectedIndex = i;
                return;
            }
        }
        if (QualityComboBox.Items.Count > 0) QualityComboBox.SelectedIndex = 0;
    }

    private void SelectPreferredQualityByLabel(string label)
    {
        for (int i = 0; i < QualityComboBox.Items.Count; i++)
        {
            if (QualityComboBox.Items[i] is ComboBoxItem ci && string.Equals(ci.Tag?.ToString(), label, StringComparison.OrdinalIgnoreCase))
            {
                QualityComboBox.SelectedIndex = i;
                return;
            }
        }
        if (QualityComboBox.Items.Count > 0) QualityComboBox.SelectedIndex = 0;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "انتخاب پوشه مقصد دانلود", InitialDirectory = DestinationTextBox.Text };
        if (dlg.ShowDialog(this) == true)
        {
            DestinationTextBox.Text = dlg.FolderName;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        string path = DestinationTextBox.Text.Trim();
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (QueueRowViewModel r in _rows) r.IsSelected = true;
    }

    private void DeselectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (QueueRowViewModel r in _rows) r.IsSelected = false;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_settings) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _settingsService.Save(_settings);
            DestinationTextBox.Text = _settings.DefaultDownloadDirectory;
            ApplyFontSize(_settings.BaseFontSize);
            ApplyFontFamilyByKey(_settings.FontFamily);
            ShowToast("تنظیمات با موفقیت ذخیره شد.");
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        new AboutDialog { Owner = this }.ShowDialog();
    }

    private void ToggleLang_Click(object sender, RoutedEventArgs e)
    {
        Strings.Current.IsPersian = !Strings.Current.IsPersian;
        _settings.Language = Strings.Current.IsPersian ? "FA" : "EN";
        _settingsService.Save(_settings);
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        bool nextDark = !ThemeManager.IsDark;
        ThemeManager.ApplyTheme(nextDark);
        ThemeBtn.Content = nextDark ? "Light" : "Dark";
        _settings.Theme = nextDark ? "MidnightNavyDark" : "IvoryLight";
        _settingsService.Save(_settings);
    }

    private void FontMinus_Click(object sender, RoutedEventArgs e) => ApplyFontSize(_settings.BaseFontSize - 1);
    private void FontPlus_Click(object sender, RoutedEventArgs e) => ApplyFontSize(_settings.BaseFontSize + 1);

    private void ApplyFontSize(double size)
    {
        _settings.BaseFontSize = Math.Clamp(size, 10, 22);
        FontSize = _settings.BaseFontSize;
    }


    private void FooterLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    private void ApplyFontFamilyByKey(string? fontKey)
    {
        string resKey = fontKey switch
        {
            "IranNastaliq" => "IranNastaliqFont",
            "ClassicSerif" => "ClassicLatinSerifFont",
            _ => "GoharFont"
        };
        if (Application.Current.Resources[resKey] is FontFamily ff)
        {
            FontFamily = ff;
        }
    }



    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
    }

    private void HideToast_Click(object sender, RoutedEventArgs e) => ToastBanner.Visibility = Visibility.Collapsed;

    private sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        public RelayCommand(Action execute) => _execute = execute;
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _execute();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}
