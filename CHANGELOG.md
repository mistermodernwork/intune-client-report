# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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

[Unreleased]: https://github.com/mistermodernwork/intune-client-report/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/mistermodernwork/intune-client-report/releases/tag/v1.0.0
