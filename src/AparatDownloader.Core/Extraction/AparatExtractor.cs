using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AparatDownloader.Core.Models;
using AparatDownloader.Core.Services;

namespace AparatDownloader.Core.Extraction;

public sealed class AparatExtractionException : Exception
{
    public string UserMessage { get; }
    public AparatExtractionException(string userMessage, string technicalDetail, Exception? inner = null)
        : base(technicalDetail, inner)
    {
        UserMessage = userMessage;
    }
}

public interface IAparatMetadataTransport
{
    Task<(HttpStatusCode Status, string Body)> GetStringAsync(string url, CancellationToken ct);
    Task<long?> ProbeContentLengthAsync(string url, CancellationToken ct);
}

public sealed class HttpAparatMetadataTransport : IAparatMetadataTransport
{
    private readonly HttpClient _http;

    public HttpAparatMetadataTransport(HttpClient? httpClient = null)
    {
        _http = httpClient ?? CreateDefaultClient();
    }

    public static HttpClient CreateDefaultClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "AparatDownloader/1.0 (+https://www.aparat.com)");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://www.aparat.com/");
        return client;
    }

    public async Task<(HttpStatusCode Status, string Body)> GetStringAsync(string url, CancellationToken ct)
    {
        using HttpResponseMessage resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (resp.StatusCode, body);
    }

    public async Task<long?> ProbeContentLengthAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentLength is > 0)
            {
                return resp.Content.Headers.ContentLength.Value;
            }
        }
        catch
        {
            // HEAD probing is best-effort for size estimation only.
        }
        return null;
    }
}

/// <summary>
/// Isolated Aparat public metadata & stream extractor.
/// Uses Aparat's publicly accessible JSON endpoints without bypassing DRM, login, or access controls.
/// </summary>
public sealed class AparatExtractor
{
    private readonly IAparatMetadataTransport _transport;
    private readonly AppLogger _logger;

    public AparatExtractor(IAparatMetadataTransport transport, AppLogger logger)
    {
        _transport = transport;
        _logger = logger;
    }

    public async Task<VideoMetadata> ExtractVideoAsync(string videoHash, bool probeSizes, CancellationToken ct)
    {
        string primaryUrl = $"https://www.aparat.com/api/fa/v1/video/video/show/videohash/{Uri.EscapeDataString(videoHash)}?pr=1&mf=1&referer=external";
        _logger.Info("Extractor", $"Fetching video metadata for hash={videoHash}");

        (HttpStatusCode status, string body) = await _transport.GetStringAsync(primaryUrl, ct).ConfigureAwait(false);
        if (status == HttpStatusCode.NotFound)
        {
            throw new AparatExtractionException("این ویدیو در آپارات یافت نشد یا حذف شده است. (Video not found or deleted)", $"HTTP 404 from {primaryUrl}");
        }
        if (status == HttpStatusCode.Forbidden || status == HttpStatusCode.Unauthorized)
        {
            throw new AparatExtractionException("دسترسی به این ویدیو محدود یا خصوصی است. (Private or access-restricted video)", $"HTTP {(int)status} from {primaryUrl}");
        }
        if ((int)status >= 500)
        {
            throw new AparatExtractionException("سرور آپارات موقتاً دچار خطا شده است. لطفاً بعداً دوباره تلاش کنید.", $"HTTP {(int)status} from {primaryUrl}");
        }
        if ((int)status < 200 || (int)status >= 300)
        {
            throw new AparatExtractionException($"خطا در دریافت اطلاعات ویدیو (کد {(int)status}).", $"HTTP {(int)status} from {primaryUrl}");
        }

        VideoMetadata? parsed = ParseV1VideoJson(videoHash, body);
        if (parsed is null || parsed.Qualities.Count == 0)
        {
            // Fallback to legacy public API if v1 lacks direct links.
            string fallbackUrl = $"https://www.aparat.com/etc/api/video/videohash/{Uri.EscapeDataString(videoHash)}";
            _logger.Warn("Extractor", $"Primary API returned no playable streams for {videoHash}; trying fallback.");
            (HttpStatusCode fbStatus, string fbBody) = await _transport.GetStringAsync(fallbackUrl, ct).ConfigureAwait(false);
            if ((int)fbStatus >= 200 && (int)fbStatus < 300)
            {
                parsed = ParseEtcVideoJson(videoHash, fbBody, parsed);
            }
        }

        if (parsed is null)
        {
            throw new AparatExtractionException("ساختار اطلاعات ویدیو قابل خواندن نبود یا ویدیو در دسترس نیست.", $"Failed to parse JSON for {videoHash}");
        }

        if (parsed.Qualities.Count == 0)
        {
            throw new AparatExtractionException("هیچ کیفیت قابل دانلودی برای این ویدیو یافت نشد (ممکن است خصوصی یا محدود باشد).", $"Zero qualities found for {videoHash}");
        }

        if (probeSizes)
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(TimeSpan.FromSeconds(4));
            Task<VideoQualityOption>[] tasks = parsed.Qualities.Select(async q =>
            {
                if (q.EstimatedSizeBytes is null && q.Protocol == StreamProtocol.DirectMp4)
                {
                    long? size = await _transport.ProbeContentLengthAsync(q.StreamUrl, probeCts.Token).ConfigureAwait(false);
                    return q with { EstimatedSizeBytes = size };
                }
                return q;
            }).ToArray();
            VideoQualityOption[] enriched = await Task.WhenAll(tasks).ConfigureAwait(false);
            parsed = parsed with { Qualities = enriched };
        }

        return parsed;
    }

    public async Task<PlaylistMetadata> ExtractPlaylistAsync(string playlistId, CancellationToken ct)
    {
        string url = $"https://www.aparat.com/api/fa/v1/video/playlist/one/playlist_id/{Uri.EscapeDataString(playlistId)}";
        _logger.Info("Extractor", $"Fetching playlist metadata for id={playlistId}");

        (HttpStatusCode status, string body) = await _transport.GetStringAsync(url, ct).ConfigureAwait(false);
        if (status == HttpStatusCode.NotFound)
        {
            throw new AparatExtractionException("پلی‌لیست مورد نظر یافت نشد یا حذف شده است.", $"HTTP 404 from {url}");
        }
        if (status == HttpStatusCode.Forbidden || status == HttpStatusCode.Unauthorized)
        {
            throw new AparatExtractionException("دسترسی به این پلی‌لیست محدود یا خصوصی است.", $"HTTP {(int)status} from {url}");
        }
        if ((int)status < 200 || (int)status >= 300)
        {
            throw new AparatExtractionException($"خطا در دریافت اطلاعات پلی‌لیست (کد {(int)status}).", $"HTTP {(int)status} from {url}");
        }

        PlaylistMetadata playlist = ParseV1PlaylistJson(playlistId, body);
        if (playlist.Items.Count == 0)
        {
            throw new AparatExtractionException("این پلی‌لیست خالی است یا هیچ ویدیوی عمومی در آن وجود ندارد.", $"Empty playlist {playlistId}");
        }
        return playlist;
    }

    public static VideoMetadata? ParseV1VideoJson(string videoHash, string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out JsonElement data)) return null;
        if (data.ValueKind != JsonValueKind.Object) return null;
        if (!data.TryGetProperty("attributes", out JsonElement attrs)) return null;

        string title = GetString(attrs, "title") ?? $"Aparat_{videoHash}";
        int duration = GetInt(attrs, "duration");
        string? thumb = GetString(attrs, "big_poster") ?? GetString(attrs, "small_poster");
        string? channel = GetString(attrs, "username") ?? GetString(attrs, "sender_name");

        var qualities = new List<VideoQualityOption>();

        if (attrs.TryGetProperty("file_link_all", out JsonElement linkAll) && linkAll.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in linkAll.EnumerateArray())
            {
                string profile = GetString(entry, "profile") ?? GetString(entry, "label") ?? "Unknown";
                string? streamUrl = null;
                if (entry.TryGetProperty("urls", out JsonElement urls) && urls.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement u in urls.EnumerateArray())
                    {
                        if (u.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(u.GetString()))
                        {
                            streamUrl = u.GetString();
                            break;
                        }
                    }
                }
                streamUrl ??= GetString(entry, "url");
                if (string.IsNullOrWhiteSpace(streamUrl)) continue;

                long? size = GetNullableLong(entry, "size");
                AddQualityIfValid(qualities, profile, streamUrl, size);
            }
        }

        if (qualities.Count == 0)
        {
            string? singleLink = GetString(attrs, "file_link");
            if (!string.IsNullOrWhiteSpace(singleLink))
            {
                AddQualityIfValid(qualities, "Default", singleLink, null);
            }
        }

        // Also check HLS / DASH manifest links if exposed in attributes
        string? hlsUrl = GetString(attrs, "hls_link") ?? GetString(attrs, "m3u8");
        if (!string.IsNullOrWhiteSpace(hlsUrl))
        {
            AddQualityIfValid(qualities, "HLS Adaptive", hlsUrl, null);
        }

        var ordered = qualities
            .GroupBy(q => q.StreamUrl, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(q => q.ResolutionHeight)
            .ToList();

        return new VideoMetadata(videoHash, title, duration, thumb, channel, ordered);
    }

    private static VideoMetadata? ParseEtcVideoJson(string videoHash, string json, VideoMetadata? partial)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("video", out JsonElement video) || video.ValueKind != JsonValueKind.Object)
        {
            return partial;
        }

        string title = GetString(video, "title") ?? partial?.Title ?? $"Aparat_{videoHash}";
        int duration = GetInt(video, "duration");
        if (duration == 0 && partial is not null) duration = partial.DurationSeconds;
        string? thumb = GetString(video, "big_poster") ?? partial?.ThumbnailUrl;
        string? channel = GetString(video, "username") ?? partial?.ChannelName;

        var qualities = new List<VideoQualityOption>();
        if (partial is not null) qualities.AddRange(partial.Qualities);

        string? fileLink = GetString(video, "file_link");
        if (!string.IsNullOrWhiteSpace(fileLink))
        {
            AddQualityIfValid(qualities, "Standard", fileLink, null);
        }

        return new VideoMetadata(videoHash, title, duration, thumb, channel, qualities);
    }

    public static PlaylistMetadata ParseV1PlaylistJson(string playlistId, string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        string playlistTitle = $"Playlist_{playlistId}";

        if (doc.RootElement.TryGetProperty("data", out JsonElement data) &&
            data.TryGetProperty("attributes", out JsonElement pAttrs))
        {
            playlistTitle = GetString(pAttrs, "title") ?? playlistTitle;
        }

        var items = new List<PlaylistVideoStub>();
        var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.TryGetProperty("included", out JsonElement included) && included.ValueKind == JsonValueKind.Array)
        {
            int idx = 1;
            foreach (JsonElement item in included.EnumerateArray())
            {
                string? type = GetString(item, "type");
                if (!string.Equals(type, "Video", StringComparison.OrdinalIgnoreCase)) continue;
                if (!item.TryGetProperty("attributes", out JsonElement vAttrs)) continue;

                string? uid = GetString(vAttrs, "uid") ?? GetString(item, "id");
                if (string.IsNullOrWhiteSpace(uid) || !seenHashes.Add(uid)) continue;

                string title = GetString(vAttrs, "title") ?? $"Video {idx}";
                int duration = GetInt(vAttrs, "duration");
                string? thumb = GetString(vAttrs, "big_poster") ?? GetString(vAttrs, "small_poster");
                string videoUrl = $"https://www.aparat.com/v/{uid}?playlist={playlistId}";

                items.Add(new PlaylistVideoStub(idx++, uid, title, duration, videoUrl, thumb));
            }
        }

        return new PlaylistMetadata(playlistId, playlistTitle, items.Count, items);
    }

    private static void AddQualityIfValid(List<VideoQualityOption> list, string profile, string streamUrl, long? size)
    {
        int height = ParseResolutionHeight(profile);
        StreamProtocol protocol = DetectProtocol(streamUrl);
        string format = protocol switch
        {
            StreamProtocol.HlsManifest => "HLS (.m3u8 -> MP4)",
            StreamProtocol.DashManifest => "DASH (.mpd)",
            _ => streamUrl.Contains(".webm", StringComparison.OrdinalIgnoreCase) ? "WebM" : "MP4"
        };
        string codec = format.StartsWith("WebM", StringComparison.Ordinal) ? "VP9 / Opus" : "H.264 / AAC";
        string label = height > 0 ? $"{height}p" : profile;
        list.Add(new VideoQualityOption(label, height, format, codec, streamUrl, size, protocol));
    }

    private static int ParseResolutionHeight(string profile)
    {
        Match m = Regex.Match(profile, @"(\d{3,4})\s*[pP]?");
        return m.Success && int.TryParse(m.Groups[1].Value, out int h) ? h : 0;
    }

    private static StreamProtocol DetectProtocol(string url)
    {
        if (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)) return StreamProtocol.HlsManifest;
        if (url.Contains(".mpd", StringComparison.OrdinalIgnoreCase)) return StreamProtocol.DashManifest;
        return StreamProtocol.DirectMp4;
    }

    private static string? GetString(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.String)
            return val.GetString();
        return null;
    }

    private static int GetInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out JsonElement val)) return 0;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int i)) return i;
        if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int parsed)) return parsed;
        return 0;
    }

    private static long? GetNullableLong(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out JsonElement val)) return null;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long l) && l > 0) return l;
        if (val.ValueKind == JsonValueKind.String && long.TryParse(val.GetString(), out long parsed) && parsed > 0) return parsed;
        return null;
    }
}
