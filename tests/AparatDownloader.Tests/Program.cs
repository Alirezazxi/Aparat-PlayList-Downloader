using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AparatDownloader.Core.Engine;
using AparatDownloader.Core.Extraction;
using AparatDownloader.Core.Models;
using AparatDownloader.Core.Parsing;
using AparatDownloader.Core.Services;

namespace AparatDownloader.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("=== AparatDownloader Automated Test Suite ===");

        await RunTest("1. URL Parser: Video with playlist query", TestUrlParserVideo);
        await RunTest("2. URL Parser: Playlist & trailing slash variations", TestUrlParserPlaylist);
        await RunTest("3. URL Parser: Invalid and non-Aparat URLs", TestUrlParserInvalid);
        await RunTest("4. Extractor: Multiple genuine qualities from mocked API", TestExtractorQualities);
        await RunTest("5. Extractor: 404 Deleted & 403 Private handling", TestExtractorErrors);
        await RunTest("6. Download Engine: Full single-file download + MP4 header + SHA256", TestFullDownloadAndIntegrity);
        await RunTest("7. Download Engine: Pause and Resume via HTTP 206 Range + state persistence", TestPauseAndResumeAcrossRestart);
        await RunTest("8. Download Engine: Auto-retry recovery from transient connection drop", TestTransientDropRecovery);
        await RunTest("9. Download Engine: Safe restart when server lacks Range support (HTTP 200)", TestNoRangeSafeRestart);
        await RunTest("10. Download Engine: Safe restart when ETag changes between pause & resume", TestETagChangeSafeRestart);
        await RunTest("11. Integrity: Incomplete/truncated .part file never promoted to final", TestTruncatedNotPromoted);
        await RunTest("12. Playlist Queue: Sequential order, skip unavailable, retry failed", TestPlaylistQueueSequentialAndRetry);
        await RunTest("13. Destination Manager: Collision policies (AutoRename/Overwrite/Skip)", TestCollisionPolicies);

        Console.WriteLine($"\nResult: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task RunTest(string name, Func<Task> body)
    {
        try
        {
            await body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static Task TestUrlParserVideo()
    {
        var r1 = AparatUrlParser.Parse("https://www.aparat.com/v/och5ydz?playlist=22832094");
        Assert(r1.Kind == AparatUrlKind.Video && r1.VideoHash == "och5ydz" && r1.PlaylistId == "22832094", "Video+playlist failed");
        var r2 = AparatUrlParser.Parse("aparat.com/v/och5ydz/");
        Assert(r2.Kind == AparatUrlKind.Video && r2.VideoHash == "och5ydz", "Trailing slash / no scheme failed");
        return Task.CompletedTask;
    }

    private static Task TestUrlParserPlaylist()
    {
        var r = AparatUrlParser.Parse("https://www.aparat.com/playlist/22832094/?utm_source=test");
        Assert(r.Kind == AparatUrlKind.Playlist && r.PlaylistId == "22832094", "Playlist parse failed");
        return Task.CompletedTask;
    }

    private static Task TestUrlParserInvalid()
    {
        var r1 = AparatUrlParser.Parse("https://example.com/v/abc");
        Assert(r1.Kind == AparatUrlKind.Unsupported, "Non-Aparat URL should be Unsupported");
        var r2 = AparatUrlParser.Parse("");
        Assert(r2.Kind == AparatUrlKind.Invalid, "Empty URL should be Invalid");
        return Task.CompletedTask;
    }

    private static async Task TestExtractorQualities()
    {
        string json = """
        {
          "data": {
            "attributes": {
              "title": "Test Video",
              "duration": 125,
              "file_link_all": [
                {"profile": "360p", "urls": ["https://cdn.example.com/360.mp4"]},
                {"profile": "720p", "urls": ["https://cdn.example.com/720.mp4"]}
              ]
            }
          }
        }
        """;
        var transport = new MockTransport(_ => (HttpStatusCode.OK, json));
        var ext = new AparatExtractor(transport, new AppLogger(Path.GetTempPath()));
        VideoMetadata meta = await ext.ExtractVideoAsync("och5ydz", probeSizes: false, CancellationToken.None);
        Assert(meta.Title == "Test Video" && meta.Qualities.Count == 2 && meta.Qualities[0].Label == "720p", "Quality extraction mismatch");
    }

    private static async Task TestExtractorErrors()
    {
        var ext404 = new AparatExtractor(new MockTransport(_ => (HttpStatusCode.NotFound, "{}")), new AppLogger(Path.GetTempPath()));
        bool threw404 = false;
        try { await ext404.ExtractVideoAsync("missing", false, CancellationToken.None); }
        catch (AparatExtractionException) { threw404 = true; }
        Assert(threw404, "Expected AparatExtractionException for 404");

        var ext403 = new AparatExtractor(new MockTransport(_ => (HttpStatusCode.Forbidden, "{}")), new AppLogger(Path.GetTempPath()));
        bool threw403 = false;
        try { await ext403.ExtractVideoAsync("private", false, CancellationToken.None); }
        catch (AparatExtractionException) { threw403 = true; }
        Assert(threw403, "Expected AparatExtractionException for 403");
    }

    private static byte[] MakeFakeMp4(int size)
    {
        byte[] data = new byte[size];
        new Random(42).NextBytes(data);
        // Valid MP4 ftyp header at bytes 4..7
        data[0] = 0x00; data[1] = 0x00; data[2] = 0x00; data[3] = 0x18;
        data[4] = (byte)'f'; data[5] = (byte)'t'; data[6] = (byte)'y'; data[7] = (byte)'p';
        data[8] = (byte)'i'; data[9] = (byte)'s'; data[10] = (byte)'o'; data[11] = (byte)'m';
        return data;
    }

    private static async Task TestFullDownloadAndIntegrity()
    {
        byte[] payload = MakeFakeMp4(256 * 1024);
        string sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        using var server = new LocalTestServer(payload, supportRange: true, etag: "\"v1\"");
        string dir = CreateTempDir();
        try
        {
            var engine = new ResumableDownloadEngine(new HttpClient(), new AppLogger(dir));
            string finalPath = Path.Combine(dir, "video.mp4");
            var state = new DownloadStateRecord
            {
                TaskId = "t1", VideoHash = "v1", Title = "Video",
                SourceUrl = server.Url, QualityLabel = "720p",
                PartialFilePath = finalPath + ".part", FinalFilePath = finalPath,
                TotalBytes = payload.Length, ExpectedSha256 = sha
            };
            var quality = new VideoQualityOption("720p", 720, "MP4", "H.264", server.Url, payload.Length);
            await engine.DownloadAsync(state, quality, new AppSettings(), null, CancellationToken.None);
            Assert(File.Exists(finalPath) && !File.Exists(finalPath + ".part"), "Final file not promoted or .part left behind");
            Assert(File.ReadAllBytes(finalPath).SequenceEqual(payload), "Downloaded bytes mismatch");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task TestPauseAndResumeAcrossRestart()
    {
        byte[] payload = MakeFakeMp4(512 * 1024);
        using var server = new LocalTestServer(payload, supportRange: true, etag: "\"v1\"", throttleDelayMsPerChunk: 5);
        string dir = CreateTempDir();
        try
        {
            string finalPath = Path.Combine(dir, "resume.mp4");
            string partPath = finalPath + ".part";
            var engine1 = new ResumableDownloadEngine(new HttpClient(), new AppLogger(dir));
            var state = new DownloadStateRecord
            {
                TaskId = "t2", VideoHash = "v2", Title = "Resume",
                SourceUrl = server.Url, QualityLabel = "720p",
                PartialFilePath = partPath, FinalFilePath = finalPath,
                TotalBytes = payload.Length
            };
            var quality = new VideoQualityOption("720p", 720, "MP4", "H.264", server.Url, payload.Length);

            using var cts = new CancellationTokenSource(80);
            bool paused = false;
            try { await engine1.DownloadAsync(state, quality, new AppSettings(), null, cts.Token); }
            catch (OperationCanceledException) { paused = true; }
            Assert(paused && File.Exists(partPath), "Expected pause with .part file on disk");

            long pausedBytes = new FileInfo(partPath).Length;
            Assert(pausedBytes > 0 && pausedBytes < payload.Length, $"Unexpected paused byte count: {pausedBytes}");

            // Simulate app restart: load state from disk with fresh engine instance
            DownloadStateRecord? reloaded = ResumableDownloadEngine.LoadState(ResumableDownloadEngine.GetStateFilePath(partPath));
            Assert(reloaded is not null && reloaded.DownloadedBytes == pausedBytes, "State reload mismatch");

            var engine2 = new ResumableDownloadEngine(new HttpClient(), new AppLogger(dir));
            await engine2.DownloadAsync(reloaded!, quality, new AppSettings(), null, CancellationToken.None);
            Assert(File.Exists(finalPath) && File.ReadAllBytes(finalPath).SequenceEqual(payload), "Resumed file corrupted");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task TestTransientDropRecovery()
    {
        byte[] payload = MakeFakeMp4(192 * 1024);
        using var server = new LocalTestServer(payload, supportRange: true, etag: "\"v1\"", failFirstNRequests: 2);
        string dir = CreateTempDir();
        try
        {
            string finalPath = Path.Combine(dir, "retry.mp4");
            var engine = new ResumableDownloadEngine(new HttpClient(), new AppLogger(dir));
            var state = new DownloadStateRecord
            {
                TaskId = "t3", VideoHash = "v3", Title = "Retry",
                SourceUrl = server.Url, QualityLabel = "480p",
                PartialFilePath = finalPath + ".part", FinalFilePath = finalPath,
                TotalBytes = payload.Length
            };
            var settings = new AppSettings { AutoRetryAfterFailure = true, MaxRetryAttempts = 3, InitialRetryDelaySeconds = 1 };
            var quality = new VideoQualityOption("480p", 480, "MP4", "H.264", server.Url, payload.Length);
            await engine.DownloadAsync(state, quality, settings, null, CancellationToken.None);
            Assert(File.Exists(finalPath) && File.ReadAllBytes(finalPath).SequenceEqual(payload), "Retry recovery failed");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task TestNoRangeSafeRestart()
    {
        byte[] payload = MakeFakeMp4(128 * 1024);
        using var server = new LocalTestServer(payload, supportRange: false, etag: "\"v1\"");
        string dir = CreateTempDir();
        try
        {
            string finalPath = Path.Combine(dir, "norange.mp4");
            string partPath = finalPath + ".part";
            File.WriteAllBytes(partPath, payload[..4096]);

            var engine = new ResumableDownloadEngine(new HttpClient(), new AppLogger(dir));
            var state = new DownloadStateRecord
            {
                TaskId = "t4", VideoHash = "v4", Title = "NoRange",
                SourceUrl = server.Url, QualityLabel = "360p",
                PartialFilePath = partPath, FinalFilePath = finalPath,
                DownloadedBytes = 4096, TotalBytes = payload.Length
            };
            var quality = new VideoQualityOption("360p", 360, "MP4", "H.264", server.Url, payload.Length);
            await engine.DownloadAsync(state, quality, new AppSettings(), null, CancellationToken.None);
            Assert(File.ReadAllBytes(finalPath).SequenceEqual(payload), "Non-range server restart should not duplicate bytes");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task TestETagChangeSafeRestart()
    {
        byte[] payload = MakeFakeMp4(128 * 1024);
        using var server = new LocalTestServer(payload, supportRange: true, etag: "\"v2\"");
        string dir = CreateTempDir();
        try
        {
            string finalPath = Path.Combine(dir, "etag.mp4");
            string partPath = finalPath + ".part";
            File.WriteAllBytes(partPath, new byte[4096]);

            var engine = new ResumableDownloadEngine(new HttpClient(), new AppLogger(dir));
            var state = new DownloadStateRecord
            {
                TaskId = "t5", VideoHash = "v5", Title = "ETag",
                SourceUrl = server.Url, QualityLabel = "360p",
                PartialFilePath = partPath, FinalFilePath = finalPath,
                DownloadedBytes = 4096, ETag = "\"v1\"", TotalBytes = payload.Length
            };
            var quality = new VideoQualityOption("360p", 360, "MP4", "H.264", server.Url, payload.Length);
            await engine.DownloadAsync(state, quality, new AppSettings(), null, CancellationToken.None);
            Assert(File.ReadAllBytes(finalPath).SequenceEqual(payload), "ETag change must trigger clean restart");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task TestTruncatedNotPromoted()
    {
        string dir = CreateTempDir();
        try
        {
            string partPath = Path.Combine(dir, "trunc.mp4.part");
            File.WriteAllBytes(partPath, MakeFakeMp4(1024));
            var res = await FileIntegrityValidator.VerifyFinalFileAsync(partPath, expectedTotalBytes: 2048, null, true, CancellationToken.None);
            Assert(!res.Passed, "Truncated file must fail integrity check");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static async Task TestPlaylistQueueSequentialAndRetry()
    {
        byte[] payload = MakeFakeMp4(64 * 1024);
        using var server = new LocalTestServer(payload, supportRange: true, etag: "\"pl\"");
        string dir = CreateTempDir();
        try
        {
            var logger = new AppLogger(dir);
            bool failVid2 = true;
            var transport = new MockTransport(url =>
            {
                if (url.Contains("vid2") && failVid2) return (HttpStatusCode.NotFound, "{}");
                return (HttpStatusCode.OK, """
                {
                  "data": { "attributes": { "title": "Item", "duration": 30,
                    "file_link_all": [{"profile": "720p", "urls": ["__URL__"]}]
                  }}
                }
                """.Replace("__URL__", server.Url));
            });
            var ext = new AparatExtractor(transport, logger);
            var engine = new ResumableDownloadEngine(new HttpClient(), logger);
            var qm = new PlaylistQueueManager(ext, engine, logger);

            var items = new List<PlaylistItemViewModelState>
            {
                new() { OrderIndex = 1, VideoHash = "vid1", Title = "First", IsSelected = true },
                new() { OrderIndex = 2, VideoHash = "vid2", Title = "Second", IsSelected = true },
                new() { OrderIndex = 3, VideoHash = "vid3", Title = "Third", IsSelected = true }
            };

            var settings = new AppSettings { ContinuePlaylistAfterFailure = true, AutoRetryAfterFailure = false };
            await qm.RunQueueSequentialAsync(items, dir, "720p", settings, (_, _, _) => QualityFallbackDecision.ConfirmOnceForEntirePlaylist, _ => { }, _ => { }, null, CancellationToken.None);

            Assert(items[0].Status == DownloadStatus.Completed, "Item 1 should complete");
            Assert(items[1].Status == DownloadStatus.Failed, "Item 2 should fail");
            Assert(items[2].Status == DownloadStatus.Completed, "Item 3 should continue and complete");

            // Retry failed only
            failVid2 = false;
            items[1].Status = DownloadStatus.Pending;
            await qm.RunQueueSequentialAsync(items, dir, "720p", settings, (_, _, _) => QualityFallbackDecision.ConfirmOnceForEntirePlaylist, _ => { }, _ => { }, null, CancellationToken.None);
            Assert(items.All(i => i.Status == DownloadStatus.Completed), "Retry failed should complete item 2 without redownloading 1 & 3");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static Task TestCollisionPolicies()
    {
        string dir = CreateTempDir();
        try
        {
            string existing = Path.Combine(dir, "sample.mp4");
            File.WriteAllText(existing, "x");
            string? renamed = DestinationManager.ResolveFinalPath(dir, "sample", ".mp4", FilenameCollisionPolicy.AutoRename);
            Assert(renamed is not null && renamed.EndsWith("sample (1).mp4"), "AutoRename failed");
            string? skipped = DestinationManager.ResolveFinalPath(dir, "sample", ".mp4", FilenameCollisionPolicy.Skip);
            Assert(skipped is null, "Skip failed");
            string? overwritten = DestinationManager.ResolveFinalPath(dir, "sample", ".mp4", FilenameCollisionPolicy.Overwrite);
            Assert(overwritten == existing, "Overwrite failed");
        }
        finally { Directory.Delete(dir, true); }
        return Task.CompletedTask;
    }

    private static string CreateTempDir()
    {
        string p = Path.Combine(Path.GetTempPath(), "aparat_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(p);
        return p;
    }

    private sealed class MockTransport : IAparatMetadataTransport
    {
        private readonly Func<string, (HttpStatusCode, string)> _handler;
        public MockTransport(Func<string, (HttpStatusCode, string)> handler) => _handler = handler;
        public Task<(HttpStatusCode Status, string Body)> GetStringAsync(string url, CancellationToken ct) => Task.FromResult(_handler(url));
        public Task<long?> ProbeContentLengthAsync(string url, CancellationToken ct) => Task.FromResult<long?>(null);
    }

    private sealed class LocalTestServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly byte[] _data;
        private readonly bool _supportRange;
        private readonly string _etag;
        private readonly int _delayMs;
        private int _remainingFailures;

        public string Url { get; }

        public LocalTestServer(byte[] data, bool supportRange, string etag, int failFirstNRequests = 0, int throttleDelayMsPerChunk = 0)
        {
            _data = data;
            _supportRange = supportRange;
            _etag = etag;
            _remainingFailures = failFirstNRequests;
            _delayMs = throttleDelayMsPerChunk;

            int port = GetFreePort();
            Url = $"http://127.0.0.1:{port}/video.mp4";
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    HttpListenerContext ctx = await _listener.GetContextAsync();
                    _ = Task.Run(() => HandleAsync(ctx));
                }
                catch { break; }
            }
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            try
            {
                if (Interlocked.Decrement(ref _remainingFailures) >= 0)
                {
                    ctx.Response.StatusCode = 503;
                    ctx.Response.Close();
                    return;
                }

                ctx.Response.Headers["ETag"] = _etag;
                string? range = ctx.Request.Headers["Range"];
                int start = 0;
                if (_supportRange && !string.IsNullOrEmpty(range) && range.StartsWith("bytes="))
                {
                    string spec = range["bytes=".Length..].Split('-')[0];
                    int.TryParse(spec, out start);
                    ctx.Response.StatusCode = 206;
                    ctx.Response.Headers["Accept-Ranges"] = "bytes";
                    ctx.Response.Headers["Content-Range"] = $"bytes {start}-{_data.Length - 1}/{_data.Length}";
                    ctx.Response.ContentLength64 = _data.Length - start;
                }
                else
                {
                    ctx.Response.StatusCode = 200;
                    if (_supportRange) ctx.Response.Headers["Accept-Ranges"] = "bytes";
                    ctx.Response.ContentLength64 = _data.Length;
                }

                int chunk = 16384;
                for (int offset = start; offset < _data.Length; offset += chunk)
                {
                    int len = Math.Min(chunk, _data.Length - offset);
                    await ctx.Response.OutputStream.WriteAsync(_data.AsMemory(offset, len));
                    if (_delayMs > 0) await Task.Delay(_delayMs);
                }
                ctx.Response.Close();
            }
            catch { }
        }

        private static int GetFreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
        }
    }
}
