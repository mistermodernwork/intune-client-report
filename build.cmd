@echo off
REM Builds portable single-file EXE(s). Needs .NET 8 SDK on the build machine only: winget install Microsoft.DotNet.SDK.8
cd /d "%~dp0"
dotnet publish src\IntuneClientReport\IntuneClientReport.csproj -c Release -o publish
if errorlevel 1 (echo Build failed & pause & exit /b 1)
echo Done: %~dp0publish\IntuneClientReport.exe
pause
