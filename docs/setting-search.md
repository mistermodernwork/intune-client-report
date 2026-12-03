# Setting search

The question it answers: *"Is setting X set on this device, to what, by whom, and is there a conflict or error?"*

## Where
- **IntuneClientReport.exe**: search bar above the tabs, results in the **Search results** tab.
- **IntunePolicyCompare.exe**: search box above the grid (filters the comparison).
- **tools/Find-IntuneSetting.ps1** and `IntunePolicyCompare.exe --search`: the same search without a GUI, on one file or a whole folder/share.

## What matches
A row matches when the term is part of (or, with **Exact match**, equal to) one of its names, case-insensitive:

| Name field | Example |
|---|---|
| Area/Setting | `Camera/AllowCamera`, `Update/DeferQualityUpdatesPeriodInDays` |
| Setting alone | `AllowCamera` |
| Display name | `Allow Camera`, also without spaces (`AllowCamera`) |
| CSP path | `./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera` |
| Catalog keywords | `Quality update deferral period (days)` (update ring label) |

With **Search in values** the value and the source are searched too (e.g. `XtsAes256`, `MS DM Server`).

The search covers every section, not just policies: an error message that mentions `AllowCortana` or a Win32 app id is found as well.

## Result columns
`Tab/Category · DisplayName · Setting · Value · Source · PolicyName · State`

| State | Meaning |
|---|---|
| OK | applied |
| Conflict | several providers wrote different values, the row is in `Conflicts`, or Graph reports a conflict |
| Error | event log error, Win32 app or script error, Graph reports an error |
| Warning | issue with severity Medium |
| NotConfigured (grey, "exists, not configured") | the setting is in the Settings Catalog but not set on this device |

Double-click a result to jump to its row in the tab.

## Display names: the offline catalog
`data/settings-catalog.json` is embedded in both EXEs, so names resolve without internet. The match is

1. `baseUri + offsetUri` of the catalog entry = `./<Scope>/Vendor/MSFT/Policy/Config/<Area>/<Setting>` (case-insensitive), else
2. the setting name, if it exists only once in the catalog.

The repository ships a **seed** with common Policy CSP settings. For the full catalog run

```powershell
.\tools\Update-SettingCatalog.ps1               # all definitions (large)
.\tools\Update-SettingCatalog.ps1 -PolicyCspOnly # only Policy CSP, smaller EXE
.\build.cmd
```

It reads `GET /beta/deviceManagement/configurationSettings` (permission `DeviceManagementConfiguration.Read.All`). The definitions are Microsoft's, identical in every tenant: the file contains no tenant data.

## Central evaluation
```powershell
# Which devices have a different quality update deferral?
.\tools\Find-IntuneSetting.ps1 -Json \\server\reports$ -Name DeferQualityUpdatesPeriodInDays -Exact -NoCatalogHints |
    Group-Object Value | Select-Object Name, Count, @{n='Devices';e={$_.Group.Device -join ', '}}

# Everything in conflict or error on all devices
.\tools\Find-IntuneSetting.ps1 -Json \\server\reports$ -Name / -NoCatalogHints | Where-Object State -in 'Conflict','Error'
```

`-AsJson` returns all fields (including `SectionKey`, `RowIndex`, `CspPath`).

## Performance and parity
- The index is built once per report; a search over 5,000 rows takes a few milliseconds (test: < 200 ms).
- `SettingSearchTests.PowerShellSearch_ReturnsIdenticalResults` runs `Find-IntuneSetting.ps1` in Windows PowerShell and compares its output field by field with the GUI search on the sample reports.
