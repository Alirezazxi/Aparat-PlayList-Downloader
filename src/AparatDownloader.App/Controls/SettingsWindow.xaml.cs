using System;
using System.Windows;
using System.Windows.Controls;
using AparatDownloader.Core.Models;
using Microsoft.Win32;

namespace AparatDownloader.App.Controls;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        DefaultDirBox.Text = settings.DefaultDownloadDirectory;
        MaxRetriesBox.Text = settings.MaxRetryAttempts.ToString();
        RetryDelayBox.Text = settings.InitialRetryDelaySeconds.ToString();
        SpeedLimitBox.Text = settings.SpeedLimitKiloBytesPerSec.ToString();
        AutoRetryCheck.IsChecked = settings.AutoRetryAfterFailure;
        ContinuePlaylistCheck.IsChecked = settings.ContinuePlaylistAfterFailure;
        AutoPlaylistFolderCheck.IsChecked = settings.AutoCreatePlaylistFolder;
        AutoUseNextBestCheck.IsChecked = settings.AutoUseNextBestQualityForPlaylist;

        FontSizeSlider.Value = Math.Clamp(settings.BaseFontSize, 10, 22);
        FontSizeLabel.Text = $"اندازه متن — {FontSizeSlider.Value:F1}";

        foreach (ComboBoxItem item in FontFamilyBox.Items)
        {
            if (string.Equals(item.Tag?.ToString(), settings.FontFamily, StringComparison.OrdinalIgnoreCase))
            {
                FontFamilyBox.SelectedItem = item;
                break;
            }
        }
        if (FontFamilyBox.SelectedIndex < 0) FontFamilyBox.SelectedIndex = 0;

        foreach (ComboBoxItem item in PreferredQualityBox.Items)
        {
            if (string.Equals(item.Content?.ToString(), settings.PreferredQuality, StringComparison.OrdinalIgnoreCase))
            {
                PreferredQualityBox.SelectedItem = item;
                break;
            }
        }
        if (PreferredQualityBox.SelectedIndex < 0) PreferredQualityBox.SelectedIndex = 1;

        foreach (ComboBoxItem item in CollisionBox.Items)
        {
            if (string.Equals(item.Tag?.ToString(), settings.CollisionPolicy.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                CollisionBox.SelectedItem = item;
                break;
            }
        }
        if (CollisionBox.SelectedIndex < 0) CollisionBox.SelectedIndex = 0;
    }

    private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeLabel is not null)
        {
            FontSizeLabel.Text = $"اندازه متن — {e.NewValue:F1}";
        }
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "انتخاب پوشه پیش‌فرض دانلود",
            InitialDirectory = DefaultDirBox.Text
        };
        if (dlg.ShowDialog(this) == true)
        {
            DefaultDirBox.Text = dlg.FolderName;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _settings.DefaultDownloadDirectory = DefaultDirBox.Text.Trim();
        if (PreferredQualityBox.SelectedItem is ComboBoxItem qItem && qItem.Content is string qStr)
            _settings.PreferredQuality = qStr;
        if (FontFamilyBox.SelectedItem is ComboBoxItem fItem && fItem.Tag is string fTag)
            _settings.FontFamily = fTag;
        _settings.BaseFontSize = FontSizeSlider.Value;

        if (int.TryParse(MaxRetriesBox.Text, out int mr)) _settings.MaxRetryAttempts = mr;
        if (int.TryParse(RetryDelayBox.Text, out int rd)) _settings.InitialRetryDelaySeconds = rd;
        if (int.TryParse(SpeedLimitBox.Text, out int sl)) _settings.SpeedLimitKiloBytesPerSec = sl;

        _settings.AutoRetryAfterFailure = AutoRetryCheck.IsChecked == true;
        _settings.ContinuePlaylistAfterFailure = ContinuePlaylistCheck.IsChecked == true;
        _settings.AutoCreatePlaylistFolder = AutoPlaylistFolderCheck.IsChecked == true;
        _settings.AutoUseNextBestQualityForPlaylist = AutoUseNextBestCheck.IsChecked == true;

        if (CollisionBox.SelectedItem is ComboBoxItem cItem && Enum.TryParse<FilenameCollisionPolicy>(cItem.Tag?.ToString(), out var pol))
        {
            _settings.CollisionPolicy = pol;
        }

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
