using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AparatDownloader.Core.Extraction;
using AparatDownloader.Core.Models;
using AparatDownloader.Core.Services;

namespace AparatDownloader.Core.Engine;

public sealed class PlaylistQueueProgress
{
    public int CompletedCount { get; init; }
    public int FailedCount { get; init; }
    public int SkippedCount { get; init; }
    public int TotalSelectedCount { get; init; }
    public int RemainingCount => Math.Max(0, TotalSelectedCount - CompletedCount - FailedCount - SkippedCount);
    public double OverallPercent => TotalSelectedCount > 0
        ? (double)(CompletedCount + SkippedCount) / TotalSelectedCount * 100.0
        : 0.0;
}

public enum QualityFallbackDecision
{
    SkipItem = 0,
    UseFallbackThisItemOnly = 1,
    ConfirmOnceForEntirePlaylist = 2
}

public sealed class PlaylistQueueManager
{
    private readonly AparatExtractor _extractor;
    private readonly ResumableDownloadEngine _engine;
    private readonly AppLogger _logger;

    public PlaylistQueueManager(AparatExtractor extractor, ResumableDownloadEngine engine, AppLogger logger)
    {
        _extractor = extractor;
        _engine = engine;
        _logger = logger;
    }

    public static VideoQualityOption? SelectNextBestQuality(IReadOnlyList<VideoQualityOption> qualities, string preferredQuality)
    {
        if (qualities.Count == 0) return null;
        int targetHeight = 0;
        string digits = new string(preferredQuality.Where(char.IsDigit).ToArray());
        int.TryParse(digits, out targetHeight);

        if (targetHeight > 0)
        {
            VideoQualityOption? bestLowerOrEqual = qualities
                .Where(q => q.ResolutionHeight > 0 && q.ResolutionHeight <= targetHeight)
                .OrderByDescending(q => q.ResolutionHeight)
                .FirstOrDefault();
            if (bestLowerOrEqual is not null) return bestLowerOrEqual;
        }

        return qualities.OrderByDescending(q => q.ResolutionHeight).FirstOrDefault();
    }

    public async Task RunQueueSequentialAsync(
        IReadOnlyList<PlaylistItemViewModelState> items,
        string destinationDirectory,
        string preferredQuality,
        AppSettings settings,
        Func<PlaylistItemViewModelState, VideoMetadata, VideoQualityOption, QualityFallbackDecision> onQualityUnavailable,
        Action<PlaylistItemViewModelState> onItemUpdated,
        Action<PlaylistQueueProgress> onQueueProgress,
        Func<string, FilenameCollisionPolicy?>? onFileCollision,
        CancellationToken queueCt)
    {
        DestinationManager.EnsureDirectory(destinationDirectory);

        var selected = items.Where(i => i.IsSelected && i.Status != DownloadStatus.Completed).OrderBy(i => i.OrderIndex).ToList();
        int totalTarget = items.Count(i => i.IsSelected);
        bool autoUseNextBestForPlaylist = settings.AutoUseNextBestQualityForPlaylist;

        void EmitProgress()
        {
            onQueueProgress(new PlaylistQueueProgress
            {
                CompletedCount = items.Count(i => i.IsSelected && i.Status == DownloadStatus.Completed),
                FailedCount = items.Count(i => i.IsSelected && i.Status == DownloadStatus.Failed),
                SkippedCount = items.Count(i => i.IsSelected && i.Status == DownloadStatus.Skipped),
                TotalSelectedCount = totalTarget
            });
        }

        EmitProgress();

        foreach (PlaylistItemViewModelState item in selected)
        {
            queueCt.ThrowIfCancellationRequested();

            try
            {
                item.Status = DownloadStatus.Analyzing;
                item.ErrorMessage = null;
                onItemUpdated(item);

                VideoMetadata meta = item.ResolvedMetadata
                    ?? await _extractor.ExtractVideoAsync(item.VideoHash, probeSizes: true, queueCt).ConfigureAwait(false);
                item.ResolvedMetadata = meta;

                VideoQualityOption? chosen = meta.Qualities.FirstOrDefault(q =>
                    string.Equals(q.Label, preferredQuality, StringComparison.OrdinalIgnoreCase));

                if (chosen is null)
                {
                    VideoQualityOption? nextBest = SelectNextBestQuality(meta.Qualities, preferredQuality);
                    if (nextBest is null)
                    {
                        item.Status = DownloadStatus.Skipped;
                        item.ErrorMessage = $"No playable quality available for '{meta.Title}'.";
                        onItemUpdated(item);
                        EmitProgress();
                        continue;
                    }

                    if (autoUseNextBestForPlaylist)
                    {
                        chosen = nextBest;
                        _logger.Info("PlaylistQueue", $"Auto-selected next best quality {chosen.Label} for '{meta.Title}'.");
                    }
                    else
                    {
                        QualityFallbackDecision decision = onQualityUnavailable(item, meta, nextBest);
                        if (decision == QualityFallbackDecision.ConfirmOnceForEntirePlaylist)
                        {
                            autoUseNextBestForPlaylist = true;
                            chosen = nextBest;
                            _logger.Info("PlaylistQueue", $"User confirmed once for entire playlist; using {chosen.Label} for '{meta.Title}'.");
                        }
                        else if (decision == QualityFallbackDecision.UseFallbackThisItemOnly)
                        {
                            chosen = nextBest;
                        }
                        else
                        {
                            item.Status = DownloadStatus.Skipped;
                            item.ErrorMessage = $"کیفیت {preferredQuality} در دسترس نبود (رد شد).";
                            onItemUpdated(item);
                            EmitProgress();
                            continue;
                        }
                    }
                }

                item.SelectedQuality = chosen.Label;
                item.TotalBytes = chosen.EstimatedSizeBytes;
                DestinationManager.EnsureSufficientDiskSpace(destinationDirectory, chosen.EstimatedSizeBytes);

                string safeName = DestinationManager.SanitizeFileName($"{item.OrderIndex:D2} - {meta.Title} [{chosen.Label}]");
                string ext = chosen.Protocol == StreamProtocol.HlsManifest ? ".mp4" : (chosen.Format.Contains("WebM", StringComparison.OrdinalIgnoreCase) ? ".webm" : ".mp4");

                string? finalPath = DestinationManager.ResolveFinalPath(
                    destinationDirectory, safeName, ext, settings.CollisionPolicy, onFileCollision);

                if (finalPath is null)
                {
                    item.Status = DownloadStatus.Skipped;
                    item.ErrorMessage = "به دلیل تکراری بودن نام فایل رد شد.";
                    onItemUpdated(item);
                    EmitProgress();
                    continue;
                }

                item.DestinationPath = finalPath;
                string partialPath = finalPath + ".part";

                DownloadStateRecord state = ResumableDownloadEngine.LoadState(ResumableDownloadEngine.GetStateFilePath(partialPath))
                    ?? new DownloadStateRecord
                    {
                        TaskId = $"{item.VideoHash}_{chosen.Label}",
                        VideoHash = item.VideoHash,
                        Title = meta.Title,
                        SourceUrl = chosen.StreamUrl,
                        QualityLabel = chosen.Label,
                        PartialFilePath = partialPath,
                        FinalFilePath = finalPath,
                        TotalBytes = chosen.EstimatedSizeBytes,
                        ExpectedSha256 = meta.ExpectedSha256
                    };
                state.SourceUrl = chosen.StreamUrl;
                state.FinalFilePath = finalPath;

                var itemProgress = new Progress<DownloadProgressSnapshot>(snap =>
                {
                    item.Status = snap.Status;
                    item.DownloadedBytes = snap.DownloadedBytes;
                    item.TotalBytes = snap.TotalBytes ?? item.TotalBytes;
                    item.SpeedBytesPerSec = snap.BytesPerSecond;
                    item.ProgressPercent = snap.Percentage;
                    onItemUpdated(item);
                });

                await _engine.DownloadAsync(state, chosen, settings, itemProgress, queueCt).ConfigureAwait(false);
                item.Status = DownloadStatus.Completed;
                item.ProgressPercent = 100.0;
                onItemUpdated(item);
                EmitProgress();
            }
            catch (OperationCanceledException)
            {
                if (item.Status != DownloadStatus.Completed)
                {
                    item.Status = DownloadStatus.Paused;
                    onItemUpdated(item);
                }
                EmitProgress();
                throw;
            }
            catch (Exception ex)
            {
                item.Status = DownloadStatus.Failed;
                item.ErrorMessage = ex is AparatExtractionException aex ? aex.UserMessage : ex.Message;
                _logger.Error("PlaylistQueue", $"Item '{item.Title}' failed", ex);
                onItemUpdated(item);
                EmitProgress();

                if (!settings.ContinuePlaylistAfterFailure)
                {
                    break;
                }
            }
        }
    }
}
