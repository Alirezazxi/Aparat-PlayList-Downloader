@echo off
chcp 65001 >nul
setlocal EnableExtensions
cd /d "%~dp0"

echo ========================================================
echo   Aparat PlayList Downloader - 1-Click Installer
echo   Zero Visual Studio Required  ^|  SOFTWARE-ME Edition
echo ========================================================
echo.

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [!] .NET 8 SDK was not found on this PC.
    echo Attempting automatic installation via winget...
    where winget >nul 2>&1
    if not errorlevel 1 (
        winget install Microsoft.DotNet.SDK.8 --accept-package-agreements --accept-source-agreements
    )
    where dotnet >nul 2>&1
    if errorlevel 1 (
        echo.
        echo [X] Please install .NET 8 SDK from:
        echo     https://dotnet.microsoft.com/en-us/download/dotnet/8.0
        echo Then run BUILD_AND_INSTALL.bat again.
        pause
        exit /b 1
    )
)

echo [1/3] Compiling standalone AparatDownloader.exe...
dotnet publish "%~dp0src\AparatDownloader.App\AparatDownloader.App.csproj" -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true -o "%~dp0dist"
if errorlevel 1 (
    echo.
    echo [X] Build failed. Please copy or screenshot the error above.
    pause
    exit /b 1
)

set "INSTALL_DIR=%LocalAppData%\AparatDownloader"
if not exist "%INSTALL_DIR%" mkdir "%INSTALL_DIR%"

echo [2/3] Installing to "%INSTALL_DIR%"...
copy /Y "%~dp0dist\AparatDownloader.exe" "%INSTALL_DIR%\AparatDownloader.exe" >nul

> "%INSTALL_DIR%\Uninstall.bat" (
    echo @echo off
    echo taskkill /F /IM AparatDownloader.exe ^>nul 2^>^&1
    echo del /Q "%%UserProfile%%\Desktop\Aparat PlayList Downloader.lnk" ^>nul 2^>^&1
    echo del /Q "%%AppData%%\Microsoft\Windows\Start Menu\Programs\Aparat PlayList Downloader.lnk" ^>nul 2^>^&1
    echo reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AparatDownloader" /f ^>nul 2^>^&1
    echo rmdir /S /Q "%INSTALL_DIR%"
    echo echo Aparat PlayList Downloader uninstalled.
    echo pause
)

echo [3/3] Creating Desktop ^& Start Menu shortcuts...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ws = New-Object -ComObject WScript.Shell; " ^
  "$s1 = $ws.CreateShortcut([Environment]::GetFolderPath('Desktop') + '\Aparat PlayList Downloader.lnk'); " ^
  "$s1.TargetPath = '%INSTALL_DIR%\AparatDownloader.exe'; $s1.Save(); " ^
  "$s2 = $ws.CreateShortcut([Environment]::GetFolderPath('Programs') + '\Aparat PlayList Downloader.lnk'); " ^
  "$s2.TargetPath = '%INSTALL_DIR%\AparatDownloader.exe'; $s2.Save();"

reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AparatDownloader" /v "DisplayName" /t REG_SZ /d "Aparat PlayList Downloader" /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AparatDownloader" /v "UninstallString" /t REG_SZ /d "\"%INSTALL_DIR%\Uninstall.bat\"" /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AparatDownloader" /v "DisplayIcon" /t REG_SZ /d "%INSTALL_DIR%\AparatDownloader.exe" /f >nul

echo.
echo [OK] Installation complete! Launching Aparat PlayList Downloader...
start "" "%INSTALL_DIR%\AparatDownloader.exe"
pause
