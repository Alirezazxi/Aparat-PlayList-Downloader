using System;
using System.IO;
using System.Linq;
using AparatDownloader.Core.Models;

namespace AparatDownloader.Core.Engine;

public sealed class DestinationException : Exception
{
    public string UserMessage { get; }
    public DestinationException(string userMessage, string technicalDetail, Exception? inner = null)
        : base(technicalDetail, inner)
    {
        UserMessage = userMessage;
    }
}

public static class DestinationManager
{
    public static string EnsureDirectory(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new DestinationException("مسیر پوشه مقصد انتخاب نشده است.", "Empty destination path.");
        }

        try
        {
            string full = Path.GetFullPath(folderPath);
            Directory.CreateDirectory(full);

            // Verify write permissions with a tiny probe file
            string probe = Path.Combine(full, $".write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return full;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new DestinationException("دسترسی نوشتن در پوشه مقصد وجود ندارد. لطفاً پوشه دیگری انتخاب کنید.", ex.Message, ex);
        }
        catch (IOException ex)
        {
            throw new DestinationException($"خطا در دسترسی به پوشه مقصد: {ex.Message}", ex.Message, ex);
        }
    }

    public static void EnsureSufficientDiskSpace(string folderPath, long? requiredBytes)
    {
        if (requiredBytes is null or <= 0) return;
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(folderPath)) ?? folderPath;
            var drive = new DriveInfo(root);
            // Require at least expected size + 10 MB safety margin
            long needed = requiredBytes.Value + (10L * 1024 * 1024);
            if (drive.AvailableFreeSpace < needed)
            {
                throw new DestinationException(
                    $"فضای خالی دیسک کافی نیست. فضای مورد نیاز: {VideoQualityOption.FormatBytes(needed)}، فضای آزاد: {VideoQualityOption.FormatBytes(drive.AvailableFreeSpace)}.",
                    $"Insufficient disk space on {root}: free={drive.AvailableFreeSpace}, needed={needed}");
            }
        }
        catch (DestinationException)
        {
            throw;
        }
        catch
        {
            // Ignore DriveInfo failures on UNC/virtual paths.
        }
    }

    public static string SanitizeFileName(string rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return "Aparat_Video";
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(rawTitle.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        cleaned = cleaned.TrimEnd('.');
        if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "Aparat_Video";
        return cleaned.Length > 120 ? cleaned[..120].TrimEnd() : cleaned;
    }

    public static string? ResolveFinalPath(
        string directory,
        string baseFileName,
        string extension,
        FilenameCollisionPolicy policy,
        Func<string, FilenameCollisionPolicy?>? askUserCallback = null)
    {
        string ext = extension.StartsWith('.') ? extension : "." + extension;
        string candidate = Path.Combine(directory, baseFileName + ext);

        if (!File.Exists(candidate)) return candidate;

        FilenameCollisionPolicy effective = policy;
        if (effective == FilenameCollisionPolicy.Ask && askUserCallback is not null)
        {
            effective = askUserCallback(candidate) ?? FilenameCollisionPolicy.AutoRename;
        }

        switch (effective)
        {
            case FilenameCollisionPolicy.Overwrite:
                return candidate;
            case FilenameCollisionPolicy.Skip:
                return null;
            case FilenameCollisionPolicy.AutoRename:
            default:
                int counter = 1;
                string unique;
                do
                {
                    unique = Path.Combine(directory, $"{baseFileName} ({counter++}){ext}");
                } while (File.Exists(unique));
                return unique;
        }
    }
}
