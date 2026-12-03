@echo off
REM Builds both portable single-file EXEs into .\publish
REM Needs the .NET SDK on the build machine only (see global.json): winget install Microsoft.DotNet.SDK.10
REM Usage: build.cmd [nopause]
setlocal
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
for %%P in (IntuneClientReport IntunePolicyCompare) do (
  dotnet publish src\%%P\%%P.csproj -c Release -o publish
  if errorlevel 1 (echo Build failed: %%P & if /i not "%~1"=="nopause" pause & exit /b 1)
)
echo Done:
echo   %~dp0publish\IntuneClientReport.exe
echo   %~dp0publish\IntunePolicyCompare.exe
if /i not "%~1"=="nopause" pause
