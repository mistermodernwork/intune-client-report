# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- `IntuneTools.sln` with `src/IntuneClientReport`, `src/IntunePolicyCompare` (skeleton), shared library `src/Shared` and xUnit tests in `tests/`.
- Shared report model: loads report JSON into sections, wraps single-entry lists written by Windows PowerShell, normalizes legacy `\/Date()\/` values.
- Anonymized sample reports (`tests/samples/`, `PC-DEMO01`/`PC-DEMO02`, `contoso.com`).
- GitHub Actions: `build.yml` (build, test, publish smoke test, PSScriptAnalyzer on `scripts/` and `tools/`) and `release.yml` (on tag `v*`: both EXEs plus SHA256 hashes attached to the GitHub release, notes taken from this file).
- `global.json`, `Directory.Build.props` (central version and author), `.gitattributes`, `PSScriptAnalyzerSettings.psd1`.
- Offline settings catalog `data/settings-catalog.json` (seed: 49 common Policy CSP settings), embedded in the EXEs; maps PolicyManager Area/Setting to Settings Catalog display names via `baseUri`/`offsetUri`, falls back to a unique setting name.
- Global setting search engine in the shared library: technical CSP name, display name, CSP path or catalog keyword, case-insensitive substring or exact match, optional search in values; reports OK/Conflict/Error/Warning per row and lists catalog settings that are not configured on the device.
- Tests for catalog mapping, search rules, performance (5,000 rows < 200 ms) and parity between the GUI search and `Find-IntuneSetting.ps1`.
- `tools/Find-IntuneSetting.ps1`: the same setting search on one or many report JSON files (e.g. a share), with `-Exact`, `-InValues`, `-AsJson`; no GUI and no admin rights needed.
- `tools/Update-SettingCatalog.ps1`: downloads all Settings Catalog definitions from Graph (`beta/deviceManagement/configurationSettings`) into `data/settings-catalog.json`; `-PolicyCspOnly` keeps the EXE small.
- Collector: `AppliedPolicies` now has `Scope` (Device/User, reads `PolicyManager\current\<UserSID>`), `CspPath`, `FriendlyName`, `Description` (from the catalog, `-CatalogPath`), `PolicyName` (with `-ResolveWithGraph`, matched on catalog id or setting name) and `State` (OK/Conflict/Error).
- Report GUI: search bar (search-as-you-type, 250 ms debounce) over all sections with a **Search results** tab (Tab · DisplayName · Setting · Value · Source · PolicyName · State), "Exact match" and "Search in values" toggles, grey "exists, not configured" rows; double-click jumps to the row in its tab.
- Report GUI: **Open JSON…** and `IntuneClientReport.exe --json <file> [--search <term>]` to view a report from another device.
- Compare engine in the shared library: A↔B diff (key = Scope + Area + Setting, case-insensitive) with status Equal / Different / Only in A / Only in B / Conflict in A/B, plus Win32 apps (result and error code), scripts, enrollments, Graph policy states, Entra join/PRT, co-management, hardware/BIOS/OS build, Defender and BitLocker; N-device matrix.
- Configurable ignore list `data/compare-ignore.json` (device identities, timestamps, sync times; wildcards), built in or next to the EXE.
- Exports: HTML diff report, CSV and Markdown for A↔B and the N-device matrix; baseline writer ("Save as baseline") without device identities.
- Compare CLI: `--a/--b`, `--folder`, `--out` (html/csv/md), `--only-diff`, `--save-baseline`, `--search`; exit code 0 = equal, 1 = differences, 2 = error.
- Third anonymized sample `PC-DEMO03`; tests for diff counts, keys, ignore list, matrix, baseline round trip, exports and CLI exit codes.
- **Intune Policy Compare** (`IntunePolicyCompare.exe`, portable, no admin): load A/B by drag & drop or file dialog (or a folder for N devices), summary cards, colored grid (Category · DisplayName · Setting · Value A · Value B · Source A · Source B · Status), "Differences only", the same setting search as the report, export to HTML/CSV/Markdown, "Save A as baseline", live mode "This device" (runs the collector elevated and loads it as B).
- Documentation: README with screenshots (anonymized sample data), `docs/architecture.md`, `docs/json-schema.md`, `docs/setting-search.md`, `docs/compare.md`.
### Changed
- `Get-IntuneClientReport.ps1`: PSScriptAnalyzer clean (`Get-RegValues` renamed to `Get-RegValueList`, no empty catch block).
- `build.cmd` builds both EXEs into `publish\` (`build.cmd nopause` for unattended use).
- Author is MisterModernWork.
- High-DPI mode is set in the project file instead of the manifest (WFAC010).
- `Get-IntuneClientReport.ps1` is saved as UTF-8 with BOM so Windows PowerShell 5.1 reads non-ASCII text correctly.
- Collector: dates are written as `yyyy-MM-dd HH:mm:ss` text and list sections always as JSON arrays, so Windows PowerShell 5.1 and PowerShell 7 read reports the same way.
- Report GUI scales with the display DPI (auto-sized buttons and bars).
- Both GUIs open at 90 % of the screen working area.
