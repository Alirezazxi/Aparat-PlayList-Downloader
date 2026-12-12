using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace AparatDownloader.Setup;

public partial class InstallerWindow : Window
{
    public InstallerWindow()
    {
        InitializeComponent();
        InstallDirBox.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AparatPlayListDownloader");
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select Installation Directory",
            InitialDirectory = InstallDirBox.Text
        };
        if (dlg.ShowDialog(this) == true)
        {
            InstallDirBox.Text = Path.Combine(dlg.FolderName, "AparatPlayListDownloader");
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        string installDir = InstallDirBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(installDir))
        {
            MessageBox.Show(this, "Please select a valid installation directory.", "Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        InstallBtn.IsEnabled = false;
        BrowseBtn.IsEnabled = false;
        InstallDirBox.IsEnabled = false;
        CancelBtn.IsEnabled = false;

        bool createDesktop = DesktopShortcutCheck.IsChecked == true;
        bool createStartMenu = StartMenuShortcutCheck.IsChecked == true;
        bool registerUninstall = RegisterUninstallCheck.IsChecked == true;
        bool launchAfter = LaunchAfterCheck.IsChecked == true;

        try
        {
            StatusText.Text = "Extracting application files...";
            InstallProgress.Value = 25;

            string targetExe = Path.Combine(installDir, "AparatDownloader.exe");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(installDir);
                using Stream? res = Assembly.GetExecutingAssembly().GetManifestResourceStream("AparatDownloader.exe");
                if (res is null) throw new FileNotFoundException("Embedded application payload not found.");
                using var fs = new FileStream(targetExe, FileMode.Create, FileAccess.Write);
                res.CopyTo(fs);
            });

            InstallProgress.Value = 60;
            StatusText.Text = "Creating shortcuts...";

            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Aparat PlayList Downloader.lnk");
            string startMenuLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Aparat PlayList Downloader.lnk");

            await Task.Run(() =>
            {
                if (createDesktop) CreateShortcut(desktopLnk, targetExe);
                if (createStartMenu) CreateShortcut(startMenuLnk, targetExe);
            });

            InstallProgress.Value = 85;
            if (registerUninstall)
            {
                StatusText.Text = "Registering uninstaller...";
                string uninstallBat = Path.Combine(installDir, "Uninstall.bat");
                File.WriteAllText(uninstallBat,
                    $"@echo off\r\ntaskkill /F /IM AparatDownloader.exe >nul 2>&1\r\ndel /Q \"{desktopLnk}\" >nul 2>&1\r\ndel /Q \"{startMenuLnk}\" >nul 2>&1\r\nreg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\AparatPlayListDownloader\" /f >nul 2>&1\r\nrmdir /S /Q \"{installDir}\"\r\n");

                using RegistryKey? key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\AparatPlayListDownloader");
                key?.SetValue("DisplayName", "Aparat PlayList Downloader");
                key?.SetValue("DisplayIcon", targetExe);
                key?.SetValue("UninstallString", $"\"{uninstallBat}\"");
                key?.SetValue("Publisher", "Alireza Abbaszadeh");
            }

            InstallProgress.Value = 100;
            StatusText.Text = "Installation complete!";

            if (launchAfter)
            {
                Process.Start(new ProcessStartInfo(targetExe) { UseShellExecute = true });
            }

            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Installation failed: {ex.Message}";
            InstallBtn.IsEnabled = true;
            BrowseBtn.IsEnabled = true;
            InstallDirBox.IsEnabled = true;
            CancelBtn.IsEnabled = true;
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath)
    {
        string escapedLnk = shortcutPath.Replace("'", "''");
        string escapedTarget = targetPath.Replace("'", "''");
        string cmd = $"$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{escapedLnk}'); $s.TargetPath = '{escapedTarget}'; $s.Save()";
        var psi = new ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -Command \"{cmd}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using Process? p = Process.Start(psi);
        p?.WaitForExit();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
