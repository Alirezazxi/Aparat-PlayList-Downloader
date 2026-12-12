# Aparat PlayList Downloader

A reliable, bilingual (FA/EN) Windows desktop application for downloading publicly accessible Aparat videos and playlists with HTTP Range pause/resume, file integrity verification, sequential playlist queue management, and 1-click `.bat` compilation without Visual Studio.

## Quick Start (No Visual Studio or Programming Knowledge Needed)

1. Extract the ZIP archive to any folder.
2. Double-click **`BUILD_AND_INSTALL.bat`**.
   - Checks for `.NET 8 SDK` (installs via `winget` or guides you if missing).
   - Compiles a standalone `AparatDownloader.exe` with embedded `Gohar` & `IranNastaliq` fonts and icon.
   - Installs to `%LOCALAPPDATA%\AparatDownloader\` (no admin rights required), creates Desktop & Start Menu shortcuts, and launches the app.

To run the offline automated test suite, double-click **`RUN_TESTS.bat`**.

## Architecture

- **`AparatDownloader.Core`**:
  - `AparatUrlParser`: Parses `/v/{hash}`, `/v/{hash}?playlist={id}`, `/playlist/{id}`, and embed URLs with or without trailing slashes/query parameters.
  - `AparatExtractor`: Isolated public JSON API client (`/api/fa/v1/video/video/show/videohash/...`, `/api/fa/v1/video/playlist/one/playlist_id/...`, and `/etc/api/video/videohash/...` fallback). Only lists genuinely available qualities.
  - `ResumableDownloadEngine` & `FileIntegrityValidator`: Downloads to `.part` temporary files, persists `.part.state.json` for cross-restart resume, validates `206 Partial Content`, `Content-Range`, `ETag`, `Last-Modified`, expected size, SHA-256 (when available), and MP4/WebM/TS container headers before atomic rename. Safely restarts if the server lacks `Accept-Ranges: bytes`.
  - `PlaylistQueueManager`: Downloads selected playlist items sequentially (1-by-1) in original order, supports pause/resume/skip/cancel and retry-failed-only without re-downloading completed items.
  - `DestinationManager`, `SettingsService`, `AppLogger`: Disk space & permission checks, filename collision policies, persistent JSON settings, and sanitized daily logs.
- **`AparatDownloader.App`**: WPF desktop UI (`net8.0-windows`, `RollForward=Major`) with Ivory Light & Midnight Navy Dark themes, live FA/EN switching, `A-`/`A+` font scaling, and custom `SEMessageBox` dialogs.

## Dependencies & Limitations

- **Runtime/Build**: .NET 8 SDK (`net8.0-windows` — runs on .NET 8, 9, or 10 via `RollForward=Major`). Zero external NuGet packages required.
- **Optional**: `ffmpeg` on `PATH` if an Aparat video is only served as an HLS `.m3u8` segmented stream and you want automatic remuxing from `.ts` to `.mp4` (otherwise `.ts` is delivered intact).
- **Aparat Infrastructure Notes**: Uses only publicly accessible Aparat endpoints and does not bypass DRM, login walls, or private/restricted video controls. If Aparat updates its public JSON schema, only `AparatExtractor.cs` needs updating.
