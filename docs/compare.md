# Intune Policy Compare

Portable, no admin rights: it only reads report JSON files (live mode elevates the collector separately).

## Use cases
| Case | How |
|---|---|
| Device vs device: *"why does it work on PC A and not on PC B?"* | load A and B, or drop both files on the window |
| Device vs baseline | **Save A as baseline…** on a golden device, later load the baseline as A |
| Before vs after (policy change, update) | the same device's reports from two points in time |
| N devices | **Load folder…** or drop three or more files: matrix of all devices |
| Compare with this device | **This device (live, admin)** runs the collector and loads the result as B |

## Comparison logic
- Policies: key = `Scope + Area + Setting`, case-insensitive (`device/camera/allowcamera`). Device and user scope are different keys.
- Also compared: Win32 apps (result and error code per app id), scripts (result), enrollments (state/type per provider), Graph policy states, Entra join and PRT, co-management, hardware/BIOS/OS build, TPM, Secure Boot, Defender and BitLocker.
- Status per key:

| Status | Meaning | Color |
|---|---|---|
| Equal | same value | green |
| Different | different value | red |
| Only in A / Only in B | present on one side only | yellow |
| Conflict in A / B / A+B | conflict reported on that device | orange |

- Values are compared as text (trimmed, case-sensitive).

## Ignore list
`compare-ignore.json`: names of properties, settings or columns to skip; `*` and `?` work.
Search order: `--ignore <file>`, `compare-ignore.json` next to the EXE, built-in default ([`data/compare-ignore.json`](../data/compare-ignore.json)): computer name, serial, device id, UPN, user SID, boot/sync/write times, disk free, signature age.

```json
{ "ignore": [ "ComputerName", "SerialNumber", "*LastWrite*", "*SyncTime*" ] }
```

## Exports
- **HTML**: summary cards and colored table, self-contained, for mail and tickets.
- **CSV**: `;`-separated, UTF-8 with BOM (opens in Excel).
- **Markdown**: table for tickets, wikis and blog posts.

"Differences only" applies to the grid and to every export.

## Command line
```
IntunePolicyCompare.exe --a a.json --b b.json [--out diff.html|.csv|.md] [--only-diff]
IntunePolicyCompare.exe --folder <dir> [--out matrix.html] [--only-diff]
IntunePolicyCompare.exe --save-baseline report.json --out baseline.json [--name "Golden device"]
IntunePolicyCompare.exe --search <term> --json report.json [--exact] [--in-values]
IntunePolicyCompare.exe --redact <report.json|folder> [--out <file|folder>]

  --ignore <file>          ignore list
  --catalog <file>         settings catalog for display names
  --format <html|csv|md>   output format (default: from the --out extension)
  --help
```
Without `--out`, the differences are printed as Markdown.
`--redact` writes a copy with user, device and tenant identities replaced (see [deployment.md](deployment.md#redaction)).

| Exit code | Meaning |
|---|---|
| 0 | equal (A↔B) / no differing row (folder) |
| 1 | differences found |
| 2 | usage or input error |

Example: a scheduled check against a baseline:
```powershell
& .\IntunePolicyCompare.exe --a .\baseline.json --b $latestReport --out "\\server\diffs\$env:COMPUTERNAME.html" --only-diff
if ($LASTEXITCODE -eq 1) { Write-Warning 'Device drifted from the baseline' }
```

The EXE uses the console subsystem so that cmd and PowerShell receive the exit code. Started from Explorer it releases its console window and shows the GUI. Plain file or folder arguments (no `--` options) open in the GUI.
