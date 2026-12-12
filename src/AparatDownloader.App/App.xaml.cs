using System.Windows;
using AparatDownloader.App.Themes;

namespace AparatDownloader.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeManager.ApplyTheme(isDark: false);
    }
}
