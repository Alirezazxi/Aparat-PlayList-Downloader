using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AparatDownloader.App.Controls;

public enum SEMessageChoice
{
    Ok,
    Yes,
    No,
    AutoRename,
    Overwrite,
    Skip,
    ApplyToPlaylist
}

public partial class SEMessageBox : Window
{
    public SEMessageChoice ResultChoice { get; private set; } = SEMessageChoice.Ok;

    private SEMessageBox(string title, string message, FlowDirection flow)
    {
        InitializeComponent();
        FlowDirection = flow;
        TitleText.Text = title;
        MessageText.Text = message;
    }

    public static void ShowInfo(Window? owner, string title, string message, FlowDirection flow = FlowDirection.RightToLeft)
    {
        var dlg = new SEMessageBox(title, message, flow) { Owner = owner };
        dlg.AddButton("تأیید / OK", SEMessageChoice.Ok, isPrimary: true);
        dlg.ShowDialog();
    }

    public static bool ShowConfirm(Window? owner, string title, string message, FlowDirection flow = FlowDirection.RightToLeft)
    {
        var dlg = new SEMessageBox(title, message, flow) { Owner = owner };
        dlg.AddButton("بله / Yes", SEMessageChoice.Yes, isPrimary: true);
        dlg.AddButton("خیر / No", SEMessageChoice.No, isPrimary: false);
        dlg.ShowDialog();
        return dlg.ResultChoice == SEMessageChoice.Yes;
    }

    public static SEMessageChoice ShowCollisionPrompt(Window? owner, string filePath)
    {
        var dlg = new SEMessageBox("فایل تکراری — Duplicate File",
            $"فایل زیر از قبل در پوشه مقصد وجود دارد:\n{filePath}\n\nچگونه ادامه دهیم؟",
            FlowDirection.RightToLeft) { Owner = owner };
        dlg.AddButton("تغییر نام خودکار", SEMessageChoice.AutoRename, isPrimary: true);
        dlg.AddButton("بازنویسی", SEMessageChoice.Overwrite, isPrimary: false);
        dlg.AddButton("رد کردن", SEMessageChoice.Skip, isPrimary: false);
        dlg.ShowDialog();
        return dlg.ResultChoice;
    }


    public static AparatDownloader.Core.Engine.QualityFallbackDecision ShowPlaylistFallbackPrompt(
        Window? owner, string videoTitle, string preferredQuality, string nextBestQuality)
    {
        var dlg = new SEMessageBox(
            "کیفیت جایگزین — Fallback Quality",
            $"کیفیت انتخابی ({preferredQuality}) برای ویدیوی «{videoTitle}» موجود نیست.\n\nآیا مایلید با بهترین کیفیت موجود بعدی ({nextBestQuality}) برای کل پلی‌لیست به‌صورت خودکار ادامه دهید؟",
            FlowDirection.RightToLeft) { Owner = owner };
        dlg.AddButton("بله، برای کل پلی‌لیست", SEMessageChoice.ApplyToPlaylist, isPrimary: true);
        dlg.AddButton("فقط همین ویدیو", SEMessageChoice.Yes, isPrimary: false);
        dlg.AddButton("رد کردن", SEMessageChoice.Skip, isPrimary: false);
        dlg.ShowDialog();
        return dlg.ResultChoice switch
        {
            SEMessageChoice.ApplyToPlaylist => AparatDownloader.Core.Engine.QualityFallbackDecision.ConfirmOnceForEntirePlaylist,
            SEMessageChoice.Yes => AparatDownloader.Core.Engine.QualityFallbackDecision.UseFallbackThisItemOnly,
            _ => AparatDownloader.Core.Engine.QualityFallbackDecision.SkipItem
        };
    }

    private void AddButton(string text, SEMessageChoice choice, bool isPrimary)
    {
        var btn = new Button
        {
            Content = text,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(14, 7, 14, 7),
            Cursor = System.Windows.Input.Cursors.Hand,
            FontFamily = (FontFamily)Application.Current.Resources["GoharFont"],
            FontSize = 12.5,
            Background = (Brush)Application.Current.Resources[isPrimary ? "NavyDeepBrush" : "BgCardBrush"],
            Foreground = (Brush)Application.Current.Resources[isPrimary ? "TextOnNavyBrush" : "TextPrimaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources[isPrimary ? "GoldAccentBrush" : "BorderStrongBrush"],
            BorderThickness = new Thickness(1)
        };
        btn.Click += (_, _) =>
        {
            ResultChoice = choice;
            Close();
        };
        ButtonPanel.Children.Add(btn);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        ResultChoice = SEMessageChoice.No;
        Close();
    }
}
