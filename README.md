# Intune Client Report

![version](https://img.shields.io/badge/version-1.4.0-blue) ![platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078d4) ![license](https://img.shields.io/badge/license-MIT-green)

**gpresult for Intune.** Two portable Windows tools (single EXE each, no .NET install needed):

- **IntuneClientReport.exe** runs on the client and shows which MDM policy sets what, from which source, where the conflicts are and what failed, with a global setting search.
- **IntunePolicyCompare.exe** compares reports: device vs device, device vs baseline, before vs after, or many devices side by side. It only reads JSON files, so it needs no admin rights.

![Setting search in Intune Client Report](docs/images/report-search.png)

## Features

### Intune Client Report
- Every applied MDM/CSP setting (`PolicyManager\current`, device **and** user scope) with the source that set it (Intune, other MDM, local), its CSP path, Settings Catalog display name and description.
- **Global setting search**: type `AllowCamera`, `Update/DeferQualityUpdatesPeriodInDays`, "Allow Camera", "Quality update deferral period" or just `camera`. The search covers **all** sections and shows value, source, Intune policy name and state (OK / Conflict / Error). Catalog settings that exist but are not set on the device appear as grey "exists, not configured" rows. Double-click jumps to the row.
- Conflicts: the same setting from several providers, and GPO + MDM overlap (co-management).
- **Without a tenant sign-in**: failed settings with the CSP path, result code, SyncML status, reason and next step (e.g. `0x87D101F4` = SyncML 500); policy names, expected values and conflicts between policies from Intune "Export JSON" files in a `policies` folder; local compliance checks (BitLocker, Secure Boot, firewall, Defender, OS version, …) against an exported compliance policy. See [docs/local-diagnostics.md](docs/local-diagnostics.md).
- MDM / Entra ID / device registration errors from the event logs (grouped, with counts).
- Entra join and PRT state, MDM enrollment, last sync, co-management flags.
- Intune Win32 app and PowerShell script results, and **every Intune Management Extension log error in plain words** (MSI/installer exit codes like 1603, app codes like 0x87D1041C, download, hash, timeout, sign-in, proxy, script signature, detection …) with the app name and a next step.
- **Windows Autopilot and device preparation (v2)**, collected automatically: Autopilot profile, tenant and OOBE settings, device preparation requirements (Windows version, Entra join, TPM), Enrollment Status Page tracking per Win32 app, and failed OOBE steps. See [docs/autopilot.md](docs/autopilot.md).
- **Important event log errors in plain words**: Autopilot (807, 815, 908, TPM attestation …), provisioning, OOBE, blue screens, unexpected restarts, disk, services, Windows Update, BitLocker key backup, LAPS.
- Hardware and security: model, BIOS, OS build, TPM, Secure Boot, BitLocker, Defender.
- Optional: Intune policy names, per-setting conflict/error and the Autopilot registration via Microsoft Graph: delegated sign-in without an app registration or client secret, also with a code on another device (`--devicecode`).
- HTML and JSON report; open a JSON from another device with **Open JSON…**.

### Intune Policy Compare
| | |
|---|---|
| ![A vs B](docs/images/compare-ab.png) | ![N devices](docs/images/compare-matrix.png) |

- **A ↔ B**: "Why does it work on PC A and not on PC B?" Status per setting: Equal, Different, Only in A, Only in B, Conflict in A/B. Policies are keyed by Scope + Area + Setting; apps (state/error code), scripts, enrollment, Entra join/PRT, co-management, hardware/BIOS/OS build, Defender and BitLocker are compared too.
- **Baseline**: "Save A as baseline" writes a golden device without identities (serials, device IDs, UPNs, timestamps) to compare future devices against.
- **Before / after**: the same device at two points in time.
- **N devices**: a folder of reports becomes a matrix that shows which setting differs on which device.
- Summary cards, red/yellow/green grid, "Differences only", the same setting search as the report.
- Export to HTML, CSV and Markdown (for tickets and blog posts).
- Ignore list `compare-ignore.json` (wildcards) for volatile values.
- Live mode "This device": runs the collector elevated and loads the result as B.
- CLI for automation, with exit code 0 = equal, 1 = differences, 2 = error.

## Download
Get both EXEs and `SHA256SUMS.txt` from the [latest release](https://github.com/mistermodernwork/intune-client-report/releases/latest).

```powershell
Get-FileHash .\IntuneClientReport.exe -Algorithm SHA256   # compare with SHA256SUMS.txt
gh attestation verify .\IntuneClientReport.exe --repo mistermodernwork/intune-client-report   # built by this repo's release workflow
```

## Usage

### Report on a client
Start `IntuneClientReport.exe` (it asks for admin rights) and click **Run report**. Results open in tabs; output goes to `C:\ProgramData\IntuneClientReport\` (HTML + JSON).

```cmd
IntuneClientReport.exe --json \\server\reports\IntuneClientReport-PC-DEMO01.json --search camera
IntuneClientReport.exe --policies \\server\intune\policy-exports
IntunePolicyCompare.exe --explain -2016345612
IntunePolicyCompare.exe --explain 1603
```

The collector also runs on its own (Windows PowerShell 5.1 or PowerShell 7, as admin):
```powershell
.\scripts\Get-IntuneClientReport.ps1 -IncludeMdmDiag
.\scripts\Get-IntuneClientReport.ps1 -ResolveWithGraph -Days 14
.\scripts\Get-IntuneClientReport.ps1 -UseDeviceCode
.\scripts\Get-IntuneClientReport.ps1 -EventsOnly -EventLogPath C:\Temp\AutopilotLogs -Days 30
```

### Whole fleet (headless, Intune)
```cmd
IntuneClientReport.exe --collect --out C:\Reports [--redact]
```
Deploy the EXE as a Win32 app and run [`scripts/intune/Invoke-IntuneClientReportCollection.ps1`](scripts/intune/Invoke-IntuneClientReportCollection.ps1) as a remediation: one current JSON per device on a share or in Azure Blob, plus a one-line summary per device in the Intune portal. See [docs/deployment.md](docs/deployment.md).

### Share a report safely
**Save redacted copy…** in the report GUI, or
```cmd
IntunePolicyCompare.exe --redact report.json
```
replaces computer name, serial, device/enrollment ids, UPNs, user SIDs, profile paths and the tenant name with stable placeholders. Settings and values stay, so vendors and support can still work with it.

### Search report JSON files without the GUI
```powershell
.\tools\Find-IntuneSetting.ps1 -Json .\IntuneClientReport-PC-DEMO01.json -Name camera
.\tools\Find-IntuneSetting.ps1 -Json \\server\reports -Name DeferQualityUpdatesPeriodInDays -Exact -NoCatalogHints |
    Format-Table Device, Value, Source, State
```
It prints the same columns and the same hits as the GUI search (enforced by a test).

### Compare
```cmd
IntunePolicyCompare.exe --a PC-DEMO01.json --b PC-DEMO02.json --out diff.html --only-diff
IntunePolicyCompare.exe --a baseline.json --b PC-DEMO03.json --out diff.md
IntunePolicyCompare.exe --folder \\server\reports --out matrix.csv --only-diff
IntunePolicyCompare.exe --save-baseline PC-DEMO01.json --out baseline.json --name "Golden device"
IntunePolicyCompare.exe --search camera --json PC-DEMO01.json
```
```powershell
& .\IntunePolicyCompare.exe --a a.json --b b.json
if ($LASTEXITCODE -eq 1) { 'Differences found' }
```
See [docs/compare.md](docs/compare.md) for all options.

## Build
```cmd
winget install Microsoft.DotNet.SDK.10
build.cmd
```
→ `publish\IntuneClientReport.exe` and `publish\IntunePolicyCompare.exe` (win-x64, self-contained single file, target .NET 8). The SDK is only needed on the build machine.

```cmd
dotnet test IntuneTools.sln
```

Refresh the offline settings catalog (the repo ships a seed with common Policy CSP settings):
```powershell
.\tools\Update-SettingCatalog.ps1 -PolicyCspOnly   # Graph sign-in, DeviceManagementConfiguration.Read.All
.\build.cmd
```

## Repository layout
```
src/IntuneClientReport/    report GUI (WinForms), embeds the collector and the catalog
src/IntunePolicyCompare/   compare GUI + CLI
src/Shared/                report model, catalog, search, diff engine, exports
scripts/                   Get-IntuneClientReport.ps1 (collector)
scripts/intune/            Invoke-IntuneClientReportCollection.ps1 (fleet collection, Intune remediation)
tools/                     Find-IntuneSetting.ps1, Update-SettingCatalog.ps1
data/                      settings-catalog.json, compare-ignore.json
tests/                     xUnit tests, anonymized sample reports
docs/                      architecture, JSON schema, setting search, compare, deployment, local diagnostics
```

## Documentation
- [Architecture](docs/architecture.md)
- [Report JSON schema](docs/json-schema.md)
- [Setting search](docs/setting-search.md)
- [Intune Policy Compare](docs/compare.md)
- [Deployment at scale and data protection](docs/deployment.md)
- [Local diagnostics without a tenant sign-in](docs/local-diagnostics.md)
- [Windows Autopilot, device preparation and event log errors](docs/autopilot.md)
- [Security policy](SECURITY.md)

## Privacy
Reports contain device data (computer name, serial number, UPN, user SIDs, tenant, device ID). Keep them inside your organization and share only redacted copies (`--redact`, **Save redacted copy…**). Baselines written by Intune Policy Compare leave those identities out. Nothing is sent anywhere unless you use `-ResolveWithGraph` / `-UseDeviceCode` (reads from your own tenant) or the fleet script with a destination you configure. Details: [docs/deployment.md](docs/deployment.md#data-protection).

## Roadmap
- [x] Global setting search (CSP name, Settings Catalog display name, CSP path, value) across all sections and in JSON
- [x] Offline settings catalog for friendly names
- [x] Intune Policy Compare: device vs device, baseline, before/after, N devices
- [x] GitHub Actions release builds
- [x] Headless fleet collection, redaction, build provenance attestation
- [ ] Full Settings Catalog in the release build (generated in CI from a service principal)
- [x] Local diagnostics without a sign-in: error reasons (SyncML), policy names and conflicts from policy exports, compliance checks
- [x] Windows Autopilot / device preparation and important event log errors
- [ ] Code-signed EXEs
- [ ] ARM64 builds

## Author
MisterModernWork · [github.com/mistermodernwork](https://github.com/mistermodernwork)

## License
[MIT](LICENSE)
