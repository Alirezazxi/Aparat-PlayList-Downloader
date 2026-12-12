using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AparatDownloader.Core.Models;
using AparatDownloader.Core.Services;

namespace AparatDownloader.Core.Engine;

public sealed class ResumableDownloadEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly HttpClient _http;
    private readonly AppLogger _logger;

    public ResumableDownloadEngine(HttpClient? httpClient, AppLogger logger)
    {
        _http = httpClient ?? CreateDownloadClient();
        _logger = logger;
    }

    public static HttpClient CreateDownloadClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxConnectionsPerServer = 8,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(45)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "AparatDownloader/1.0 (+https://www.aparat.com)");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://www.aparat.com/");
        return client;
    }

    public static string GetStateFilePath(string partialFilePath) => partialFilePath + ".state.json";

    public static DownloadStateRecord? LoadState(string stateFilePath)
    {
        try
        {
            if (!File.Exists(stateFilePath)) return null;
            string json = File.ReadAllText(stateFilePath);
            return JsonSerializer.Deserialize<DownloadStateRecord>(json, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveState(DownloadStateRecord state)
    {
        try
        {
            string statePath = GetStateFilePath(state.PartialFilePath);
            string? dir = Path.GetDirectoryName(statePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
            File.WriteAllText(statePath, JsonSerializer.Serialize(state, JsonOpts));
        }
        catch
        {
            // Ignore transient state write errors; partial file remains on disk.
        }
    }

    public static void CleanupState(string partialFilePath)
    {
        try
        {
            string statePath = GetStateFilePath(partialFilePath);
            if (File.Exists(statePath)) File.Delete(statePath);
        }
        catch
        {
        }
    }

    public async Task<DownloadStateRecord> DownloadAsync(
        DownloadStateRecord state,
        VideoQualityOption quality,
        AppSettings settings,
        IProgress<DownloadProgressSnapshot>? progress,
        CancellationToken ct)
    {
        if (quality.Protocol == StreamProtocol.HlsManifest)
        {
            return await DownloadHlsAsync(state, quality, settings, progress, ct).ConfigureAwait(false);
        }

        if (quality.Protocol == StreamProtocol.DashManifest)
        {
            throw new InvalidOperationException("DASH (.mpd) manifests require external muxing and are not directly supported without ffmpeg.");
        }

        string partialPath = state.PartialFilePath;
        string? partialDir = Path.GetDirectoryName(partialPath);
        if (!string.IsNullOrEmpty(partialDir)) Directory.CreateDirectory(partialDir);

        int attempt = 0;
        int maxRetries = settings.AutoRetryAfterFailure ? settings.MaxRetryAttempts : 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await ExecuteHttpRangeDownloadAsync(state, quality.StreamUrl, settings, progress, ct).ConfigureAwait(false);

                // Verify integrity before promoting .part -> final filename
                progress?.Report(new DownloadProgressSnapshot
                {
                    DownloadedBytes = state.DownloadedBytes,
                    TotalBytes = state.TotalBytes,
                    Status = DownloadStatus.Verifying,
                    StatusDetail = "در حال بررسی یکپارچگی فایل...",
                    SupportsRange = state.SupportsRange
                });

                IntegrityCheckResult check = await FileIntegrityValidator.VerifyFinalFileAsync(
                    partialPath, state.TotalBytes, state.ExpectedSha256, checkMediaHeader: true, ct).ConfigureAwait(false);

                if (!check.Passed)
                {
                    state.Status = DownloadStatus.Failed;
                    state.LastError = check.FailureReason ?? "Integrity check failed.";
                    SaveState(state);
                    throw new IOException(state.LastError);
                }

                FileIntegrityValidator.PromotePartialToFinal(partialPath, state.FinalFilePath, overwrite: true);
                CleanupState(partialPath);

                state.Status = DownloadStatus.Completed;
                state.LastError = null;
                progress?.Report(new DownloadProgressSnapshot
                {
                    DownloadedBytes = state.DownloadedBytes,
                    TotalBytes = state.TotalBytes ?? state.DownloadedBytes,
                    Status = DownloadStatus.Completed,
                    StatusDetail = "دانلود با موفقیت تکمیل شد.",
                    SupportsRange = state.SupportsRange
                });
                _logger.Info("Engine", $"Completed download: {state.FinalFilePath} ({state.DownloadedBytes} bytes)");
                return state;
            }
            catch (OperationCanceledException)
            {
                state.Status = DownloadStatus.Paused;
                SaveState(state);
                _logger.Info("Engine", $"Paused/Cancelled download at {state.DownloadedBytes} bytes: {state.Title}");
                throw;
            }
            catch (Exception ex) when (attempt < maxRetries && IsTransientError(ex))
            {
                attempt++;
                int delaySec = Math.Min(
                    settings.MaxRetryDelaySeconds,
                    settings.InitialRetryDelaySeconds * (int)Math.Pow(2, Math.Min(attempt - 1, 5)));
                _logger.Warn("Engine", $"Transient error on '{state.Title}' (attempt {attempt}/{maxRetries}): {ex.Message}. Retrying in {delaySec}s.");

                state.Status = DownloadStatus.Reconnecting;
                state.LastError = ex.Message;
                SaveState(state);

                progress?.Report(new DownloadProgressSnapshot
                {
                    DownloadedBytes = state.DownloadedBytes,
                    TotalBytes = state.TotalBytes,
                    Status = DownloadStatus.Reconnecting,
                    StatusDetail = $"تلاش مجدد ({attempt}/{maxRetries}) تا {delaySec} ثانیه دیگر...",
                    SupportsRange = state.SupportsRange
                });

                await Task.Delay(TimeSpan.FromSeconds(delaySec), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                state.Status = DownloadStatus.Failed;
                state.LastError = ex.Message;
                SaveState(state);
                _logger.Error("Engine", $"Download failed for '{state.Title}'", ex);
                throw;
            }
        }
    }

    private async Task ExecuteHttpRangeDownloadAsync(
        DownloadStateRecord state,
        string url,
        AppSettings settings,
        IProgress<DownloadProgressSnapshot>? progress,
        CancellationToken ct)
    {
        string partialPath = state.PartialFilePath;
        long existingBytes = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        state.DownloadedBytes = existingBytes;

        if (state.TotalBytes is > 0 && existingBytes == state.TotalBytes.Value)
        {
            _logger.Info("Engine", $"Partial file already matches expected total ({existingBytes} bytes); proceeding to verification.");
            return;
        }

        if (state.TotalBytes is > 0 && existingBytes > state.TotalBytes.Value)
        {
            _logger.Warn("Engine", $"Partial file ({existingBytes}) exceeds expected size ({state.TotalBytes}); resetting partial file.");
            File.Delete(partialPath);
            existingBytes = 0;
            state.DownloadedBytes = 0;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (existingBytes > 0)
        {
            req.Headers.Range = new RangeHeaderValue(existingBytes, null);
            _logger.Info("Engine", $"Requesting Range: bytes={existingBytes}- for '{state.Title}'");
        }

        using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        RangeValidationResult validation = FileIntegrityValidator.ValidateResumeResponse(
            resp, existingBytes, state.ETag, state.LastModified);

        if (!validation.IsValid)
        {
            if (existingBytes > 0 && (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ||
                (validation.FailureReason?.Contains("ETag", StringComparison.OrdinalIgnoreCase) ?? false) ||
                (validation.FailureReason?.Contains("Last-Modified", StringComparison.OrdinalIgnoreCase) ?? false)))
            {
                // Remote resource changed or offset invalid -> safe restart from 0
                _logger.Warn("Engine", $"Safe restart required: {validation.FailureReason}");
                if (File.Exists(partialPath)) File.Delete(partialPath);
                state.DownloadedBytes = 0;
                state.ETag = null;
                state.LastModified = null;
                SaveState(state);
                await ExecuteHttpRangeDownloadAsync(state, url, settings, progress, ct).ConfigureAwait(false);
                return;
            }
            throw new IOException(validation.FailureReason ?? $"HTTP {(int)resp.StatusCode}");
        }

        state.SupportsRange = validation.IsResumable;
        state.ETag = validation.ETag ?? state.ETag;
        state.LastModified = validation.LastModified ?? state.LastModified;
        if (validation.TotalLength is > 0)
        {
            state.TotalBytes = validation.TotalLength;
        }

        FileMode fileMode;
        if (existingBytes > 0 && validation.StartByte == 0 && !validation.IsResumable)
        {
            // Server does not support Range and returned full stream from byte 0: never append blindly!
            _logger.Warn("Engine", "Server does not support Range resume; restarting safely from byte 0.");
            progress?.Report(new DownloadProgressSnapshot
            {
                DownloadedBytes = 0,
                TotalBytes = state.TotalBytes,
                Status = DownloadStatus.Downloading,
                StatusDetail = "سرور از ادامه دانلود (Range) پشتیبانی نمی‌کند؛ شروع امن از ابتدا...",
                SupportsRange = false
            });
            fileMode = FileMode.Create;
            state.DownloadedBytes = 0;
        }
        else if (existingBytes > 0 && validation.StartByte == existingBytes)
        {
            fileMode = FileMode.Append;
        }
        else
        {
            fileMode = FileMode.Create;
            state.DownloadedBytes = 0;
        }

        state.Status = DownloadStatus.Downloading;
        SaveState(state);

        await using Stream netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fs = new FileStream(partialPath, fileMode, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);

        byte[] buffer = new byte[131072];
        var sw = Stopwatch.StartNew();
        var throttleWatch = Stopwatch.StartNew();
        long bytesSinceLastReport = 0;
        long bytesInCurrentSecond = 0;
        long lastSavedBytes = state.DownloadedBytes;

        while (true)
        {
            int read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0) break;

            // Prevent writing beyond known TotalBytes
            if (state.TotalBytes is > 0 && state.DownloadedBytes + read > state.TotalBytes.Value)
            {
                int allowed = (int)Math.Max(0, state.TotalBytes.Value - state.DownloadedBytes);
                if (allowed == 0) break;
                read = allowed;
            }

            await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            state.DownloadedBytes += read;
            bytesSinceLastReport += read;
            bytesInCurrentSecond += read;

            // Optional speed limit throttling
            if (settings.SpeedLimitKiloBytesPerSec > 0)
            {
                long maxBytesPerSec = (long)settings.SpeedLimitKiloBytesPerSec * 1024;
                if (bytesInCurrentSecond >= maxBytesPerSec)
                {
                    long elapsedMs = throttleWatch.ElapsedMilliseconds;
                    if (elapsedMs < 1000)
                    {
                        await Task.Delay((int)(1000 - elapsedMs), ct).ConfigureAwait(false);
                    }
                    bytesInCurrentSecond = 0;
                    throttleWatch.Restart();
                }
            }

            if (sw.ElapsedMilliseconds >= 250)
            {
                double speed = bytesSinceLastReport / Math.Max(0.05, sw.Elapsed.TotalSeconds);
                progress?.Report(new DownloadProgressSnapshot
                {
                    DownloadedBytes = state.DownloadedBytes,
                    TotalBytes = state.TotalBytes,
                    BytesPerSecond = speed,
                    Status = DownloadStatus.Downloading,
                    StatusDetail = state.SupportsRange ? "در حال دانلود (قابل توقف و ادامه)" : "در حال دانلود",
                    SupportsRange = state.SupportsRange
                });
                bytesSinceLastReport = 0;
                sw.Restart();

                if (state.DownloadedBytes - lastSavedBytes >= 512 * 1024)
                {
                    SaveState(state);
                    lastSavedBytes = state.DownloadedBytes;
                }
            }
        }

        await fs.FlushAsync(ct).ConfigureAwait(false);
        SaveState(state);
    }

    private async Task<DownloadStateRecord> DownloadHlsAsync(
        DownloadStateRecord state,
        VideoQualityOption quality,
        AppSettings settings,
        IProgress<DownloadProgressSnapshot>? progress,
        CancellationToken ct)
    {
        _logger.Info("Engine", $"Downloading HLS manifest: {quality.StreamUrl}");
        using HttpResponseMessage manifestResp = await _http.GetAsync(quality.StreamUrl, ct).ConfigureAwait(false);
        manifestResp.EnsureSuccessStatusCode();
        string manifestText = await manifestResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        Uri baseUri = new(quality.StreamUrl);
        var segmentUrls = new List<string>();
        foreach (string rawLine in manifestText.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("#", StringComparison.Ordinal)) continue;
            Uri resolved = Uri.TryCreate(line, UriKind.Absolute, out Uri? abs) ? abs : new Uri(baseUri, line);
            segmentUrls.Add(resolved.ToString());
        }

        if (segmentUrls.Count == 0)
        {
            throw new IOException("HLS manifest contained no playable media segments.");
        }

        // If sub-playlist (.m3u8), follow first variant
        if (segmentUrls.Count > 0 && segmentUrls[0].Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            var subQuality = quality with { StreamUrl = segmentUrls[0] };
            return await DownloadHlsAsync(state, subQuality, settings, progress, ct).ConfigureAwait(false);
        }

        string tempTs = state.PartialFilePath + ".ts";
        string? dir = Path.GetDirectoryName(tempTs);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        await using (var fs = new FileStream(tempTs, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
        {
            for (int i = 0; i < segmentUrls.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                byte[] segBytes = await _http.GetByteArrayAsync(segmentUrls[i], ct).ConfigureAwait(false);
                await fs.WriteAsync(segBytes, ct).ConfigureAwait(false);
                state.DownloadedBytes += segBytes.Length;
                progress?.Report(new DownloadProgressSnapshot
                {
                    DownloadedBytes = i + 1,
                    TotalBytes = segmentUrls.Count,
                    Status = DownloadStatus.Downloading,
                    StatusDetail = $"دانلود قطعه HLS {i + 1} از {segmentUrls.Count}",
                    SupportsRange = false
                });
            }
            await fs.FlushAsync(ct).ConfigureAwait(false);
        }

        // Try remuxing with ffmpeg if installed on PATH; otherwise deliver valid .ts
        bool remuxed = await TryRemuxWithFfmpegAsync(tempTs, state.PartialFilePath, ct).ConfigureAwait(false);
        string sourceToPromote = remuxed ? state.PartialFilePath : tempTs;
        string finalDest = remuxed ? state.FinalFilePath : Path.ChangeExtension(state.FinalFilePath, ".ts");

        FileIntegrityValidator.PromotePartialToFinal(sourceToPromote, finalDest, overwrite: true);
        if (remuxed && File.Exists(tempTs)) File.Delete(tempTs);
        state.FinalFilePath = finalDest;
        state.Status = DownloadStatus.Completed;
        CleanupState(state.PartialFilePath);
        return state;
    }

    private static async Task<bool> TryRemuxWithFfmpegAsync(string inputTs, string outputMp4, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("ffmpeg", $"-y -i \"{inputTs}\" -c copy \"{outputMp4}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            using Process? proc = Process.Start(psi);
            if (proc is null) return false;
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode == 0 && File.Exists(outputMp4) && new FileInfo(outputMp4).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsTransientError(Exception ex) =>
        ex is HttpRequestException || ex is TaskCanceledException || ex is IOException;
}
