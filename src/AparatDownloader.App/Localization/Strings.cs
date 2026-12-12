using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace AparatDownloader.App.Localization;

public sealed class Strings : INotifyPropertyChanged
{
    public static Strings Current { get; } = new();

    private bool _isPersian = true;
    public bool IsPersian
    {
        get => _isPersian;
        set
        {
            if (_isPersian == value) return;
            _isPersian = value;
            OnPropertyChanged(string.Empty);
        }
    }

    public FlowDirection AppFlowDirection => IsPersian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public string LangToggleText => IsPersian ? "EN" : "FA";

    public string AppTitle => IsPersian ? "دانلودر ویدیو و پلی‌لیست آپارات" : "Aparat PlayList Downloader";
    public string UrlLabel => IsPersian ? "آدرس ویدیو یا پلی‌لیست آپارات" : "Aparat Video or Playlist URL";
    public string AnalyzeBtn => IsPersian ? "تحلیل لینک" : "Analyze";
    public string QualityLabel => IsPersian ? "کیفیت ویدیو" : "Video Quality";
    public string DestinationLabel => IsPersian ? "پوشه مقصد" : "Destination Folder";
    public string BrowseBtn => IsPersian ? "انتخاب پوشه" : "Browse";
    public string StartBtn => IsPersian ? "شروع دانلود" : "Start Download";
    public string PauseBtn => IsPersian ? "توقف موقت" : "Pause";
    public string ResumeBtn => IsPersian ? "ادامه دانلود" : "Resume";
    public string CancelBtn => IsPersian ? "لغو" : "Cancel";
    public string RetryFailedBtn => IsPersian ? "تلاش مجدد ناموفق‌ها" : "Retry Failed";
    public string SettingsBtn => IsPersian ? "تنظیمات" : "Settings";
    public string AboutBtn => IsPersian ? "درباره ما" : "About";
    public string QueueHeader => IsPersian ? "صف دانلود و لیست پخش" : "Download Queue & Playlist";
    public string OverallProgressLabel => IsPersian ? "پیشرفت کلی پلی‌لیست" : "Overall Playlist Progress";
    public string CurrentProgressLabel => IsPersian ? "پیشرفت فایل جاری" : "Current File Progress";
    public string SelectAllBtn => IsPersian ? "انتخاب همه" : "Select All";
    public string DeselectAllBtn => IsPersian ? "لغو انتخاب" : "Deselect All";
    public string OpenFolderBtn => IsPersian ? "باز کردن پوشه" : "Open Folder";

    public string StatusWaiting => IsPersian ? "در انتظار تحلیل لینک..." : "Waiting for analysis.";
    public string StatusAnalyzing => IsPersian ? "در حال تحلیل ویدیو..." : "Analyzing video...";
    public string StatusQualities => IsPersian ? "در حال دریافت کیفیت‌های موجود..." : "Retrieving available qualities...";
    public string StatusReady => IsPersian ? "آماده دانلود" : "Ready to download.";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
