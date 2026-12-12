using System;
using System.Text.RegularExpressions;
using AparatDownloader.Core.Models;

namespace AparatDownloader.Core.Parsing;

public static class AparatUrlParser
{
    private static readonly Regex VideoPathRegex = new(
        @"^/(?:v|video/video/embed/videohash)/(?<hash>[A-Za-z0-9_-]{3,32})(?:/.*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PlaylistPathRegex = new(
        @"^/playlist/(?<id>[0-9]{1,20})(?:/.*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static ParsedAparatUrl Parse(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return new ParsedAparatUrl(AparatUrlKind.Invalid, rawUrl ?? string.Empty, string.Empty, null, null, "URL is empty.");
        }

        string trimmed = rawUrl.Trim();
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmed.StartsWith("aparat.com", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("www.aparat.com", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "https://" + trimmed;
            }
            else
            {
                return new ParsedAparatUrl(AparatUrlKind.Invalid, rawUrl, string.Empty, null, null, "Invalid URL format.");
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return new ParsedAparatUrl(AparatUrlKind.Invalid, rawUrl, string.Empty, null, null, "Malformed URL.");
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return new ParsedAparatUrl(AparatUrlKind.Unsupported, rawUrl, uri.ToString(), null, null, "Only HTTP/HTTPS URLs are supported.");
        }

        string host = uri.Host.ToLowerInvariant();
        if (host != "aparat.com" && host != "www.aparat.com" && !host.EndsWith(".aparat.com", StringComparison.Ordinal))
        {
            return new ParsedAparatUrl(AparatUrlKind.Unsupported, rawUrl, uri.ToString(), null, null, "URL does not belong to aparat.com.");
        }

        string path = uri.AbsolutePath.TrimEnd('/');
        if (string.IsNullOrEmpty(path))
        {
            return new ParsedAparatUrl(AparatUrlKind.Unsupported, rawUrl, uri.ToString(), null, null, "Homepage URL does not reference a video or playlist.");
        }

        Match playlistMatch = PlaylistPathRegex.Match(path);
        if (playlistMatch.Success)
        {
            string playlistId = playlistMatch.Groups["id"].Value;
            string normalized = $"https://www.aparat.com/playlist/{playlistId}";
            return new ParsedAparatUrl(AparatUrlKind.Playlist, rawUrl, normalized, null, playlistId);
        }

        Match videoMatch = VideoPathRegex.Match(path);
        if (videoMatch.Success)
        {
            string videoHash = videoMatch.Groups["hash"].Value;
            string? contextPlaylistId = ExtractQueryParam(uri.Query, "playlist");
            string normalized = string.IsNullOrEmpty(contextPlaylistId)
                ? $"https://www.aparat.com/v/{videoHash}"
                : $"https://www.aparat.com/v/{videoHash}?playlist={contextPlaylistId}";
            return new ParsedAparatUrl(AparatUrlKind.Video, rawUrl, normalized, videoHash, contextPlaylistId);
        }

        return new ParsedAparatUrl(AparatUrlKind.Unsupported, rawUrl, uri.ToString(), null, null, "Unsupported Aparat URL path. Expected /v/<id> or /playlist/<id>.");
    }

    private static string? ExtractQueryParam(string query, string key)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        string q = query.TrimStart('?');
        foreach (string pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            string k = Uri.UnescapeDataString(pair[..idx]);
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                string val = Uri.UnescapeDataString(pair[(idx + 1)..]);
                return string.IsNullOrWhiteSpace(val) ? null : val;
            }
        }
        return null;
    }
}
