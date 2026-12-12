using System;
using System.Collections.Generic;

namespace AparatDownloader.Core.Models;

public enum AparatUrlKind
{
    Invalid = 0,
    Unsupported = 1,
    Video = 2,
    Playlist = 3
}

public sealed record ParsedAparatUrl(
    AparatUrlKind Kind,
    string OriginalUrl,
    string NormalizedUrl,
    string? VideoHash,
    string? PlaylistId,
    string? ErrorReason = null
);

public enum StreamProtocol
{
    DirectMp4 = 0,
    HlsManifest = 1,
    DashManifest = 2,
    Unknown = 3
}

public sealed record VideoQualityOption(
    string Label,
    int ResolutionHeight,
    string Format,
    string Codec,
    string StreamUrl,
    long? EstimatedSizeBytes,
    StreamProtocol Protocol = StreamProtocol.DirectMp4
)
{
    public string DisplaySize => EstimatedSizeBytes is > 0
        ? FormatBytes(EstimatedSizeBytes.Value)
        : "Unknown";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:F2} MB";
        return $"{mb / 1024.0:F2} GB";
    }
}

public sealed record VideoMetadata(
    string VideoHash,
    string Title,
    int DurationSeconds,
    string? ThumbnailUrl,
    string? ChannelName,
    IReadOnlyList<VideoQualityOption> Qualities,
    string? ExpectedSha256 = null
)
{
    public string FormattedDuration => TimeSpan.FromSeconds(Math.Max(0, DurationSeconds)) is var ts && ts.TotalHours >= 1
        ? ts.ToString(@"hh\:mm\:ss")
        : TimeSpan.FromSeconds(Math.Max(0, DurationSeconds)).ToString(@"mm\:ss");
}

public sealed record PlaylistMetadata(
    string PlaylistId,
    string Title,
    int TotalCount,
    IReadOnlyList<PlaylistVideoStub> Items
);

public sealed record PlaylistVideoStub(
    int Index,
    string VideoHash,
    string Title,
    int DurationSeconds,
    string VideoUrl,
    string? ThumbnailUrl
);

public enum DownloadStatus
{
    Pending = 0,
    Analyzing = 1,
    Ready = 2,
    Downloading = 3,
    Paused = 4,
    Reconnecting = 5,
    Verifying = 6,
    Completed = 7,
    Failed = 8,
    Cancelled = 9,
    Skipped = 10
}

public enum FilenameCollisionPolicy
{
    Ask = 0,
    AutoRename = 1,
    Overwrite = 2,
    Skip = 3
}

public enum QueueBehavior
{
    SequentialOneByOne = 0
}

public sealed class DownloadStateRecord
{
    public string TaskId { get; set; } = string.Empty;
    public string VideoHash { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public string QualityLabel { get; set; } = string.Empty;
    public string PartialFilePath { get; set; } = string.Empty;
    public string FinalFilePath { get; set; } = string.Empty;
    public long DownloadedBytes { get; set; }
    public long? TotalBytes { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public bool SupportsRange { get; set; }
    public string? ExpectedSha256 { get; set; }
    public DownloadStatus Status { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PlaylistItemViewModelState
{
    public int OrderIndex { get; set; }
    public string VideoHash { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string VideoUrl { get; set; } = string.Empty;
    public int DurationSeconds { get; set; }
    public bool IsSelected { get; set; } = true;
    public DownloadStatus Status { get; set; } = DownloadStatus.Pending;
    public double ProgressPercent { get; set; }
    public long DownloadedBytes { get; set; }
    public long? TotalBytes { get; set; }
    public double SpeedBytesPerSec { get; set; }
    public string? SelectedQuality { get; set; }
    public string? DestinationPath { get; set; }
    public string? ErrorMessage { get; set; }
    public VideoMetadata? ResolvedMetadata { get; set; }
}

public sealed class DownloadProgressSnapshot
{
    public long DownloadedBytes { get; init; }
    public long? TotalBytes { get; init; }
    public double BytesPerSecond { get; init; }
    public DownloadStatus Status { get; init; }
    public string StatusDetail { get; init; } = string.Empty;
    public bool SupportsRange { get; init; }

    public double Percentage => TotalBytes is > 0
        ? Math.Clamp((double)DownloadedBytes / TotalBytes.Value * 100.0, 0.0, 100.0)
        : 0.0;

    public TimeSpan? EstimatedRemaining =>
        TotalBytes is > 0 && BytesPerSecond > 100
            ? TimeSpan.FromSeconds(Math.Max(0, (TotalBytes.Value - DownloadedBytes) / BytesPerSecond))
            : null;
}

public sealed class AppSettings
{
    public string DefaultDownloadDirectory { get; set; } = string.Empty;
    public string PreferredQuality { get; set; } = "720p";
    public int MaxRetryAttempts { get; set; } = 5;
    public int InitialRetryDelaySeconds { get; set; } = 2;
    public int MaxRetryDelaySeconds { get; set; } = 30;
    public bool AutoRetryAfterFailure { get; set; } = true;
    public bool ContinuePlaylistAfterFailure { get; set; } = true;
    public bool AutoCreatePlaylistFolder { get; set; } = true;
    public bool AutoUseNextBestQualityForPlaylist { get; set; } = false;
    public FilenameCollisionPolicy CollisionPolicy { get; set; } = FilenameCollisionPolicy.AutoRename;
    public QueueBehavior QueueBehavior { get; set; } = QueueBehavior.SequentialOneByOne;
    public int SpeedLimitKiloBytesPerSec { get; set; } = 0; // 0 = unlimited
    public string Language { get; set; } = "FA";
    public string Theme { get; set; } = "IvoryLight";
    public string FontFamily { get; set; } = "Gohar";
    public double BaseFontSize { get; set; } = 13.5;
}
