# Intune Client Report

**gpresult for Intune**: a portable Windows GUI tool that shows, on the client itself:

- every applied MDM/CSP setting and which source set it (Intune, other MDM, local)
- conflicts: same setting from multiple providers, and GPO + MDM overlap (co-management)
- MDM / Entra ID / device registration errors (grouped, with counts)
- Entra join and PRT state, MDM enrollment, last sync, co-management flags
- Intune Win32 app and PowerShell script results
- hardware and security: model, BIOS, OS build, TPM, Secure Boot, BitLocker, Defender
- optional: Intune policy names plus per-setting conflict/error via Microsoft Graph

## Build
```cmd
winget install Microsoft.DotNet.SDK.8
build.cmd
```
→ `publish\IntuneClientReport.exe` (self-contained single file, no .NET needed on clients, runs as admin)

## Use
Start the EXE → **Run report**. Tabs with color-coded results, filter, CSV export, full HTML report.
Output: `C:\ProgramData\IntuneClientReport\` (HTML + JSON).

The collector also runs standalone:
```powershell
.\scripts\Get-IntuneClientReport.ps1 -IncludeMdmDiag
.\scripts\Get-IntuneClientReport.ps1 -ResolveWithGraph -Days 14
```

## Roadmap
- [ ] Global setting search (CSP name, Settings Catalog display name, value) across all sections and in JSON
- [ ] Offline settings catalog for friendly names
- [ ] **Intune Policy Compare**: separate portable tool to diff reports (device vs device, baseline, before/after, N devices)
- [ ] GitHub Actions release builds

## Author
MisterModernWork · [Mister Modern Work](https://github.com/mistermodernwork)

## License
MIT
