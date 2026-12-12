@echo off
chcp 65001 >nul
setlocal EnableExtensions
cd /d "%~dp0"

echo ==============================================================
echo   Aparat PlayList Downloader - Shareable Setup.exe Builder
echo   Builds a 100%% self-contained Setup.exe for sharing
echo ==============================================================
echo.

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [X] .NET 8 SDK is required on YOUR PC to build the Setup.exe.
    echo     Recipients who receive Setup.exe will NOT need .NET installed!
    echo     Download .NET 8 SDK: https://dotnet.microsoft.com/en-us/download/dotnet/8.0
    pause
    exit /b 1
)

set "PAYLOAD_DIR=%~dp0src\AparatDownloader.Setup\Payload"
set "OUT_DIR=%~dp0dist"
if exist "%PAYLOAD_DIR%" rmdir /S /Q "%PAYLOAD_DIR%"
mkdir "%PAYLOAD_DIR%"
if not exist "%OUT_DIR%" mkdir "%OUT_DIR%"

echo [1/3] Compiling self-contained AparatDownloader.exe (zero .NET dependency)...
dotnet publish "%~dp0src\AparatDownloader.App\AparatDownloader.App.csproj" -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:EnableCompressionInSingleFile=true -o "%PAYLOAD_DIR%"
if errorlevel 1 (
    echo [X] App build failed.
    pause
    exit /b 1
)

echo [2/3] Building standalone AparatPlayListDownloader_Setup.exe...
dotnet publish "%~dp0src\AparatDownloader.Setup\AparatDownloader.Setup.csproj" -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:EnableCompressionInSingleFile=true -o "%OUT_DIR%"
if errorlevel 1 (
    echo [X] Setup.exe build failed.
    pause
    exit /b 1
)

echo [3/3] Cleaning temporary payload...
rmdir /S /Q "%PAYLOAD_DIR%"

echo.
echo [OK] SUCCESS! Shareable installer created at:
echo      "%OUT_DIR%\AparatPlayListDownloader_Setup.exe"
echo      (Anyone can run this Setup.exe without .NET or Visual Studio!)
echo.
pause
