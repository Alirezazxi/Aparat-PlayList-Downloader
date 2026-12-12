@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo Running AparatDownloader automated tests...
dotnet run --project "%~dp0tests\AparatDownloader.Tests\AparatDownloader.Tests.csproj" -c Release
echo.
pause
