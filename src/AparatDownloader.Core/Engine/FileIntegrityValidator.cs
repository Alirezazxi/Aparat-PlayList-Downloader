using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AparatDownloader.Core.Engine;

public sealed record RangeValidationResult(
    bool IsValid,
    bool IsResumable,
    long StartByte,
    long? TotalLength,
    string? ETag,
    string? LastModified,
    string? FailureReason = null
);

public sealed record IntegrityCheckResult(
    bool Passed,
    long ActualSize,
    string? ComputedSha256,
    string? FailureReason = null
);

public static class FileIntegrityValidator
{
    public static RangeValidationResult ValidateResumeResponse(
        HttpResponseMessage response,
        long expectedOffset,
        string? previousETag,
        string? previousLastModified)
    {
        string? newETag = response.Headers.ETag?.Tag ?? response.Headers.ETag?.ToString();
        string? newLastMod = response.Content.Headers.LastModified?.ToString("R");

        if (expectedOffset > 0)
        {
            if (!string.IsNullOrEmpty(previousETag) && !string.IsNullOrEmpty(newETag) &&
                !string.Equals(previousETag, newETag, StringComparison.Ordinal))
            {
                return new RangeValidationResult(false, false, 0, null, newETag, newLastMod,
                    "Remote resource ETag changed since pause; cannot safely append to partial file.");
            }

            if (!string.IsNullOrEmpty(previousLastModified) && !string.IsNullOrEmpty(newLastMod) &&
                !string.Equals(previousLastModified, newLastMod, StringComparison.Ordinal))
            {
                return new RangeValidationResult(false, false, 0, null, newETag, newLastMod,
                    "Remote resource Last-Modified changed since pause; cannot safely append.");
            }

            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var contentRange = response.Content.Headers.ContentRange;
                if (contentRange is null || !contentRange.HasRange || contentRange.From is null)
                {
                    return new RangeValidationResult(false, false, 0, null, newETag, newLastMod,
                        "Server returned 206 Partial Content without a valid Content-Range header.");
                }

                if (contentRange.From.Value != expectedOffset)
                {
                    return new RangeValidationResult(false, false, contentRange.From.Value, contentRange.Length, newETag, newLastMod,
                        $"Content-Range start ({contentRange.From.Value}) does not match expected byte offset ({expectedOffset}).");
                }

                return new RangeValidationResult(true, true, contentRange.From.Value, contentRange.Length, newETag, newLastMod);
            }

            if (response.StatusCode == HttpStatusCode.OK)
            {
                // Server ignored Range and returned the full file from byte 0.
                long? total = response.Content.Headers.ContentLength;
                return new RangeValidationResult(true, false, 0, total, newETag, newLastMod,
                    "Server does not support HTTP Range resume and returned full content from byte 0.");
            }

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                return new RangeValidationResult(false, false, expectedOffset, null, newETag, newLastMod,
                    "HTTP 416 Range Not Satisfiable (partial file may exceed remote length).");
            }
        }

        if (response.StatusCode == HttpStatusCode.OK)
        {
            bool acceptsBytes = response.Headers.AcceptRanges.Contains("bytes");
            long? total = response.Content.Headers.ContentLength;
            return new RangeValidationResult(true, acceptsBytes, 0, total, newETag, newLastMod);
        }

        return new RangeValidationResult(false, false, 0, null, newETag, newLastMod,
            $"Unexpected HTTP status {(int)response.StatusCode} ({response.ReasonPhrase}).");
    }

    public static async Task<IntegrityCheckResult> VerifyFinalFileAsync(
        string filePath,
        long? expectedTotalBytes,
        string? expectedSha256,
        bool checkMediaHeader,
        CancellationToken ct)
    {
        if (!File.Exists(filePath))
        {
            return new IntegrityCheckResult(false, 0, null, "Downloaded file does not exist.");
        }

        var info = new FileInfo(filePath);
        long actualSize = info.Length;
        if (actualSize <= 0)
        {
            return new IntegrityCheckResult(false, actualSize, null, "Downloaded file is empty (0 bytes).");
        }

        if (expectedTotalBytes is > 0 && actualSize != expectedTotalBytes.Value)
        {
            return new IntegrityCheckResult(false, actualSize, null,
                $"File size mismatch: expected {expectedTotalBytes.Value} bytes, got {actualSize} bytes (truncated or corrupted).");
        }

        if (checkMediaHeader && actualSize >= 12)
        {
            byte[] header = new byte[12];
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int read = await fs.ReadAsync(header.AsMemory(0, 12), ct).ConfigureAwait(false);
                if (read >= 8)
                {
                    string box = Encoding.ASCII.GetString(header, 4, 4);
                    // Reject HTML error pages accidentally saved as .mp4
                    string textStart = Encoding.ASCII.GetString(header, 0, Math.Min(read, 12)).TrimStart();
                    if (textStart.StartsWith("<", StringComparison.Ordinal) || textStart.StartsWith("{", StringComparison.Ordinal))
                    {
                        return new IntegrityCheckResult(false, actualSize, null,
                            "Downloaded file appears to be an HTML/JSON error page rather than a valid video stream.");
                    }
                    // For MP4, 'ftyp' is standard; allow WebM EBML (0x1A 0x45 0xDF 0xA3) or MPEG-TS (0x47)
                    bool isMp4 = box == "ftyp" || box == "moov" || box == "mdat" || box == "free";
                    bool isWebm = header[0] == 0x1A && header[1] == 0x45 && header[2] == 0xDF && header[3] == 0xA3;
                    bool isTs = header[0] == 0x47;
                    if (!isMp4 && !isWebm && !isTs)
                    {
                        return new IntegrityCheckResult(false, actualSize, null,
                            "Downloaded file header does not match MP4, WebM, or MPEG-TS container signatures.");
                    }
                }
            }
        }

        string? computedSha = null;
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            using var sha = SHA256.Create();
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            byte[] hash = await sha.ComputeHashAsync(fs, ct).ConfigureAwait(false);
            computedSha = Convert.ToHexString(hash).ToLowerInvariant();
            if (!string.Equals(computedSha, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            {
                return new IntegrityCheckResult(false, actualSize, computedSha,
                    $"SHA-256 checksum mismatch. Expected {expectedSha256}, got {computedSha}.");
            }
        }

        return new IntegrityCheckResult(true, actualSize, computedSha);
    }

    public static void PromotePartialToFinal(string partialPath, string finalPath, bool overwrite)
    {
        string? dir = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.Move(partialPath, finalPath, overwrite);
    }
}
