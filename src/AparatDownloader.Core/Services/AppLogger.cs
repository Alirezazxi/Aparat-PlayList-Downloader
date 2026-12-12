using System;
using System.IO;
using System.Text;

namespace AparatDownloader.Core.Services;

public sealed class AppLogger
{
    private readonly object _sync = new();
    private readonly string _logDirectory;

    public event Action<string>? LogLineAdded;

    public AppLogger(string? logDirectory = null)
    {
        _logDirectory = logDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AparatDownloader",
            "logs");
        Directory.CreateDirectory(_logDirectory);
    }

    public string CurrentLogFile => Path.Combine(_logDirectory, $"aparat-dl-{DateTime.UtcNow:yyyy-MM-dd}.log");

    public void Info(string category, string message) => Write("INFO", category, message, null);
    public void Warn(string category, string message) => Write("WARN", category, message, null);
    public void Error(string category, string message, Exception? ex = null) => Write("ERROR", category, message, ex);

    private void Write(string level, string category, string message, Exception? ex)
    {
        string sanitized = Sanitize(message);
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{category}] {sanitized}";
        if (ex is not null)
        {
            line += $" | {ex.GetType().Name}: {Sanitize(ex.Message)}";
        }

        lock (_sync)
        {
            try
            {
                File.AppendAllText(CurrentLogFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Avoid crashing the app if log disk write fails.
            }
        }

        LogLineAdded?.Invoke(line);
    }

    private static string Sanitize(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        return input.Replace("\r", " ").Replace("\n", " ");
    }
}
