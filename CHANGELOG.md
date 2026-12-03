# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.4.0] – 2026-12-04

Windows Autopilot, device preparation and the important event log errors, collected automatically.

### Added
- **Autopilot / ESP** (new section and tab): Autopilot profile (tenant, profile name, join type, tenant matched, decoded OOBE settings), deployment type, device preparation requirements (Windows 11 24H2 or 22H2/23H2 with KB5035942, edition, Microsoft Entra join, TPM 2.0), Enrollment Status Page tracking (IME / ConfigMgr install state, every tracked Win32 app with name, state and latest IME log error, skipped phases). Each row with `State`, `Reason` and `Hint`.
- **Event log errors** (new section and tab): Autopilot (807, 809, 815, 908, 171, 172, 100), ManagementService, provisioning, failed OOBE steps (`CloudExperienceHost` events with their `errorCode`), unexpected restarts and blue screens, disk and file system, services, application crashes, Windows Update, BitLocker key backup, LAPS. Grouped with a count, each with `Code`, `Reason` and `Hint`. New issues count Autopilot / enrollment errors and important Windows errors.
- Code table: `0x800705B4`, `0x801C03EA`, `0x801C03F3`, `0xC1036501`, `0x80180003`, `0x80180014`, `0x80180018`, `0x80180022`, `0x801C0003`, plus the event and OOBE step tables.
- Graph sign-in with a device code on another device: GUI **Sign in with code on another device**, `--collect --devicecode`, `-UseDeviceCode`. Like `-ResolveWithGraph`, it uses the Microsoft Graph PowerShell app (no app registration, no client secret). Graph also adds the Autopilot registration (group tag, profile assignment, enrollment state).
- Collector `-EventsOnly [-EventLogPath <folder>]`: the event log errors as JSON without admin rights, also from `.evtx` exports or MDM diagnostics output of another device.
- Redaction covers the Autopilot tenant id and domain.
- [docs/autopilot.md](docs/autopilot.md).

## [1.3.0] – 2026-12-03

Every Intune Management Extension error in plain words.

### Added
- **IME log errors** (new section and tab): all IME logs (`IntuneManagementExtension`, `AppWorkload`, `AppActionProcessor`, `AgentExecutor`, `HealthScripts`, `ClientHealth`, … and rolled-over copies) of the last `-Days` days. Errors, warnings with a failure code or exception, and failing exit codes (`lpExitCode: 1603`), grouped with a count, with the app name, `Code`, `Reason` and `Hint`. The reason comes from the result code, a known message (download, hash check, timeout, sign-in, proxy/TLS, script signature, detection, requirements, restart, supersedence, dependency, disk space), a .NET exception, or the message itself with its area. A new issue counts IME errors.
- Result code table: installer and script exit codes (1603, 1618, 1619, 1625, 1633, 1638, 3010, 1641, …), Windows app/MSIX codes (0x80073CF0/CF3/CFB/CFF, 0x80CF201C), Intune app codes (0x87D00213, 0x87D00324, 0x87D00329, 0x87D00607, 0x87D01201, …), hash, COM and WMI codes, from the Microsoft app installation error references. `IntunePolicyCompare.exe --explain 1603` and the search bar explain them.
- Win32 apps: `Hint`, `Applicability` and `LogDetail` (latest log error of the app); state shown by family. Scripts: `Reason`, `Hint`, `LogDetail`.
- Collector `-ImeLogOnly [-ImeLogPath <folder>]`: only the IME logs as JSON, without admin rights and without writing files (e.g. for logs copied from a user's device).
- "Search in values" also matches error reasons; IME log errors show their code as the value.

### Fixed
- Collector run with `powershell.exe -File` (Windows PowerShell 5.1) failed because `$PSScriptRoot` is empty in parameter defaults; the catalog and code table paths are now resolved after the parameters.
- Win32 app names from the IME log were not read in Windows PowerShell 5.1 (a JSON array was enumerated as one object).

## [1.2.0] – 2026-12-03

Local diagnostics without a tenant sign-in: why a setting failed, which policy it came from, whether two policies conflict, and why the device is non-compliant, read on the device.

### Added
- **Error reasons**: the collector splits MDM failure events (404 *Command failure status* and others) into `Scope`, `Area`, `Setting`, `CspPath`, `Command`, `Result` and adds `SyncML`, `Reason` and `Hint` from the new table `data/mdm-error-codes.json` (SyncML status codes, Intune's `0x87D10000` + status such as `0x87D101F4` = `-2016345612` = SyncML 500, documented codes like `0x86000002` and `0x87D1FDEE`, code families, fallback to the Windows message). Applied settings with a failure get `State = Error` and `LastError`; a new issue counts failed settings.
- **Code lookup**: type a code into the report search bar (`0x87D101F4`, `-2016345612`, `500`) or run `IntunePolicyCompare.exe --explain <code>`.
- **Policy names and conflicts from policy exports**, no sign-in on the device: put Intune "Export JSON" files (settings catalog), custom OMA-URI profiles or compliance policies (Graph JSON) in a `policies` folder next to the EXE, or choose **Policy exports…** / `--policies <dir>`. Applied settings and errors get `PolicyName`, `Expected` and `ConflictReason`; settings that several policies set to different values are marked as conflicts; new tab **Policies (local)** with applied / different / errors / missing / conflicts per policy. The search finds policy names.
- **Compliance** section: BitLocker, storage encryption, Secure Boot, code integrity, TPM, firewall, antivirus, Defender, real-time protection, antispyware, signature age, password and OS version checked on the device, named like the Graph compliance properties. With a compliance policy export: required value, policy name and state per check.
- Win32 apps: `Name` from the IME log and `Reason` for the error code.
- Intune Policy Compare: compliance checks and failed settings are compared (e.g. BitLocker off or a setting failing on one device only); baselines keep the compliance checks.
- `docs/local-diagnostics.md`; sample policy exports in `tests/samples/policies`.

### Changed
- Errors are grouped by event id, CSP path and result instead of the full message.
- Setting search: Compliance and Policies (local) rows are searchable, with their state.

## [1.1.0] – 2026-12-03

Enterprise readiness: share reports safely, collect the whole fleet headless with Intune, verify where the EXEs come from.

### Added
- **Redaction** for sharing reports with vendors, support or in issues: `IntunePolicyCompare.exe --redact <report.json|folder> [--out]` and **Save redacted copy…** in the report GUI. Computer name, serial, Entra device/enrollment/tenant/user ids, UPNs and e-mail addresses, user SIDs, user profile folders and the tenant name become stable placeholders (`DEVICE-01`, `user01@example.invalid`, `S-1-5-21-0-0-0-1001`, …), also inside error messages and paths. One mapping per run, so a redacted folder still compares and builds a matrix; file names are numbered. Settings, values, ids of apps and policies, and error codes stay.
- **Headless collection** `IntuneClientReport.exe --collect [--out] [--days] [--mdmdiag] [--redact]` for Intune, ConfigMgr and scheduled tasks: no window, log file, `IntuneClientReport-last.txt` with the result paths, exit codes 0 = report written, 1 = no report, 2 = usage error, 3 = unexpected error.
- `scripts/intune/Invoke-IntuneClientReportCollection.ps1`: fleet collection as an Intune remediation. Runs the headless collector and delivers one current JSON per device to a UNC share and/or Azure Blob (create/write-only SAS, HTTPS), with an anonymous file name when redacted, and a one-line summary per device (issues, conflicts, errors, app errors) for the Intune portal.
- `docs/deployment.md`: rollout with Intune (Win32 app + remediation), share and Blob permissions, central evaluation (fleet matrix, drift against a baseline), data protection and redaction.
- Release workflow: signed **build provenance attestation** for both EXEs (`gh attestation verify <exe> --repo mistermodernwork/intune-client-report`).
- `SECURITY.md` (private vulnerability reporting, data handling, verifying downloads), bug report template that asks for redacted reports only, Dependabot for the pinned actions and the test packages.
- Tests: redaction (every identity removed, settings kept, consistent across files, idempotent, redacted samples compare like the originals) and `--redact` on a folder.

### Changed
- Report GUI: running the collector moved into `CollectorRunner`, shared with headless mode.

## [1.0.0] – 2026-12-03

First public release: **IntuneClientReport.exe** ("gpresult for Intune") and **IntunePolicyCompare.exe**, both portable single-file EXEs (win-x64, no .NET install needed).

### Added
- **Global setting search** in the report GUI: search bar (search-as-you-type, 250 ms debounce) over all sections with a **Search results** tab (Tab · DisplayName · Setting · Value · Source · PolicyName · State). Matches the technical CSP name, the Settings Catalog display name, the CSP path or catalog keywords, case-insensitive; "Exact match" and "Search in values" toggles; grey "exists, not configured" rows for catalog settings not set on the device; double-click jumps to the row in its tab.
- Offline settings catalog `data/settings-catalog.json` (seed with 49 common Policy CSP settings), embedded in both EXEs; maps PolicyManager Area/Setting to display names via `baseUri`/`offsetUri`, falls back to a unique setting name.
- `tools/Update-SettingCatalog.ps1`: downloads all Settings Catalog definitions from Graph (`beta/deviceManagement/configurationSettings`) into `data/settings-catalog.json`; `-PolicyCspOnly` keeps the EXE small.
- `tools/Find-IntuneSetting.ps1`: the same setting search on one or many report JSON files (e.g. a share), with `-Exact`, `-InValues`, `-AsJson`; no GUI, no admin rights.
- Collector: `AppliedPolicies` with `Scope` (Device/User, reads `PolicyManager\current\<UserSID>`), `CspPath`, `FriendlyName`, `Description` (from the catalog, `-CatalogPath`), `PolicyName` (with `-ResolveWithGraph`, matched on catalog id or setting name) and `State` (OK/Conflict/Error).
- Report GUI: **Open JSON…** and `IntuneClientReport.exe --json <file> [--search <term>]` to view a report from another device.
- **Intune Policy Compare** (portable, no admin): load A/B by drag & drop or file dialog, or a folder for N devices; summary cards; colored grid (Category · DisplayName · Setting · Value A · Value B · Source A · Source B · Status); "Differences only"; the same setting search; export to HTML, CSV and Markdown; **Save A as baseline** (without device identities); live mode **This device** (runs the collector elevated and loads it as B).
- Compare engine: key = Scope + Area + Setting (case-insensitive), status Equal / Different / Only in A / Only in B / Conflict in A/B; also compares Win32 apps (result and error code), scripts, enrollments, Graph policy states, Entra join/PRT, co-management, hardware/BIOS/OS build, Defender and BitLocker; N-device matrix.
- Configurable ignore list `data/compare-ignore.json` (device identities, timestamps, sync times; wildcards), built in or next to the EXE.
- Compare CLI: `--a/--b`, `--folder`, `--out` (html/csv/md), `--only-diff`, `--save-baseline`, `--search`; exit code 0 = equal, 1 = differences, 2 = error.
- `IntuneTools.sln` with `src/IntuneClientReport`, `src/IntunePolicyCompare`, shared library `src/Shared` (report model, catalog, search, diff, exports) and xUnit tests.
- Tests: report model, catalog mapping, search rules, search performance (5,000 rows < 200 ms), parity between the GUI search and `Find-IntuneSetting.ps1`, diff counts, keys, ignore list, matrix, baseline round trip, exports and CLI exit codes. Anonymized sample reports (`PC-DEMO01`–`PC-DEMO03`, `contoso.com`).
- GitHub Actions: `build.yml` (build with warnings as errors, tests, publish smoke test, PSScriptAnalyzer on `scripts/` and `tools/`) and `release.yml` (on tag `v*`: both EXEs plus SHA256 hashes on the GitHub release, notes from this file).
- Documentation: README with screenshots, `docs/architecture.md`, `docs/json-schema.md`, `docs/setting-search.md`, `docs/compare.md`.
- `global.json`, `Directory.Build.props` (central version and author), `.gitattributes`, `PSScriptAnalyzerSettings.psd1`.

### Changed
- Collector: dates are written as `yyyy-MM-dd HH:mm:ss` text and list sections always as JSON arrays, so Windows PowerShell 5.1 and PowerShell 7 read reports the same way.
- Collector: PSScriptAnalyzer clean (`Get-RegValues` renamed to `Get-RegValueList`, no empty catch block); saved as UTF-8 with BOM so Windows PowerShell 5.1 reads non-ASCII text correctly.
- `build.cmd` builds both EXEs into `publish\` (`build.cmd nopause` for unattended use).
- Both GUIs scale with the display DPI (high-DPI mode in the project file, WFAC010) and open at 90 % of the screen working area.
- Author is MisterModernWork.

[Unreleased]: https://github.com/mistermodernwork/intune-client-report/compare/v1.4.0...HEAD
[1.4.0]: https://github.com/mistermodernwork/intune-client-report/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/mistermodernwork/intune-client-report/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/mistermodernwork/intune-client-report/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/mistermodernwork/intune-client-report/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/mistermodernwork/intune-client-report/releases/tag/v1.0.0
