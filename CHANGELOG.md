# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- `IntuneTools.sln` with `src/IntuneClientReport`, `src/IntunePolicyCompare` (skeleton), shared library `src/Shared` and xUnit tests in `tests/`.
- Shared report model: loads report JSON into sections, wraps single-entry lists written by Windows PowerShell, normalizes legacy `\/Date()\/` values.
- Anonymized sample reports (`tests/samples/`, `PC-DEMO01`/`PC-DEMO02`, `contoso.com`).
- `global.json`, `Directory.Build.props` (central version and author), `.gitattributes`, `PSScriptAnalyzerSettings.psd1`.

### Changed
- `build.cmd` builds both EXEs into `publish\` (`build.cmd nopause` for unattended use).
- Author is MisterModernWork.
- High-DPI mode is set in the project file instead of the manifest (WFAC010).
- `Get-IntuneClientReport.ps1` is saved as UTF-8 with BOM so Windows PowerShell 5.1 reads non-ASCII text correctly.
