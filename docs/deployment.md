# Deployment at scale and data protection

From one support case to the whole fleet: collect reports headless with Intune, keep one current file per device in a central place, and find drift with the matrix and the setting search.

```
 Device (SYSTEM)                                   Central                                   Admin
 ─────────────────────────────────────            ──────────────────────────────            ─────────────────────────────────
 Win32 app: IntuneClientReport.exe                 \\fs01\IntuneReports$                       IntunePolicyCompare.exe --folder
 Remediation (daily):                      ──▶     or Azure Blob container          ──▶       Find-IntuneSetting.ps1 -Json
   Invoke-IntuneClientReportCollection.ps1         one <device>.json per device               --a baseline.json --b <device>.json
   → IntuneClientReport.exe --collect              (overwritten on every run)
```

## 1. Headless collection
```cmd
IntuneClientReport.exe --collect [--out <folder>] [--days 7] [--mdmdiag] [--redact]
```
- No window. Runs as SYSTEM (Intune, ConfigMgr, scheduled task) or as an admin.
- Writes the report (JSON + HTML) to `--out` (default `%ProgramData%\IntuneClientReport`), a log `IntuneClientReport-collect.log` and `IntuneClientReport-last.txt` with the paths (`JSONPATH=…`, `HTMLPATH=…`).
- `--redact` keeps only a redacted JSON and deletes the original JSON and the HTML.
- Exit codes: `0` report written, `1` collector ran but wrote no report (see the log), `2` usage error, `3` unexpected error.
- `--graph` (policy names and Autopilot registration via Graph) needs an interactive sign-in, so it is for an admin session, not for SYSTEM. `--devicecode` signs in with a code on another device. Neither needs an app registration or a client secret (see [autopilot.md](autopilot.md#online-information-without-a-client-secret)).

## 2. Roll out with Intune
1. **Win32 app** with `IntuneClientReport.exe`, installed to `%ProgramData%\IntuneClientReport\`:
   - install command: `powershell.exe -NoProfile -Command "New-Item -ItemType Directory -Force $env:ProgramData\IntuneClientReport | Out-Null; Copy-Item .\IntuneClientReport.exe $env:ProgramData\IntuneClientReport\ -Force"`
   - detection rule: file `%ProgramData%\IntuneClientReport\IntuneClientReport.exe` exists (for updates: date modified, or a new app version with supersedence).
2. **Remediation** (Devices › Scripts and remediations) with [`scripts/intune/Invoke-IntuneClientReportCollection.ps1`](../scripts/intune/Invoke-IntuneClientReportCollection.ps1) as the **detection script**, no remediation script:
   - edit the defaults in its `param()` block first (Intune passes no parameters): `-Destination` and/or `-BlobContainerUrl` + `-SasToken`, optionally `-Redact`;
   - run as system: **yes**, 64-bit PowerShell: **yes**, schedule: daily (or hourly for an investigation).
   - The pre-remediation detection output column shows one line per device, e.g.
     `OK PC-DEMO01.json -> share | issues=1 conflicts=1 errors=3 appErrors=0`, so you can sort and filter the fleet in the portal without opening a single report.
3. Leave the remediation assigned only while you need the data, or schedule it daily for continuous drift monitoring.

### Where the reports go
| Target | When | Permissions |
|---|---|---|
| UNC share (`-Destination`) | hybrid / AD joined devices | Share and NTFS: *Domain Computers*: create files / write data, **no** list folder / read on the folder (drop box). Admins: read. |
| Azure Blob (`-BlobContainerUrl`, `-SasToken`) | Entra-only devices, internet-facing | Container SAS with **`sp=cw`** (create + write, no read/list/delete), HTTPS only, expiry ≤ 1 year, bound to a **stored access policy** so you can revoke it. Private container, no anonymous access. |

The SAS token is part of the script you upload, so Intune admins and the device's IME cache can see it. That is acceptable only because it can't read, list or delete anything: the worst case is a device writing junk files. Rotate it with the stored access policy.

## 3. Evaluate centrally
```powershell
# Matrix of the whole fleet: which settings differ between devices?
IntunePolicyCompare.exe --folder \\fs01\IntuneReports$ --out fleet.html --only-diff

# Drift against the golden device, one file per device, exit code 1 = drift
Get-ChildItem \\fs01\IntuneReports$\*.json | ForEach-Object {
    & .\IntunePolicyCompare.exe --a .\baseline.json --b $_.FullName --out ".\drift\$($_.BaseName).md" --only-diff
    [pscustomobject]@{ Device = $_.BaseName; Drift = ($LASTEXITCODE -eq 1) }
}

# Every device with a conflict or error, across the fleet
.\tools\Find-IntuneSetting.ps1 -Json \\fs01\IntuneReports$ -Name / -NoCatalogHints | Where-Object State -in 'Conflict','Error'
```
For Azure Blob, sync the container to a local folder first (`azcopy sync`, with a read SAS that only the admins have) and point the commands at that folder.

## Data protection
A report contains personal and organizational data: computer name, serial number, Entra device id, enrollment id, UPN, user SIDs and Entra user ids, tenant name, and free text from event logs (which can contain user names and paths).

- **Purpose and retention.** Collect for troubleshooting and configuration compliance, keep one current file per device (the scripts overwrite) and delete the folder when the investigation is over. Tell your works council / privacy officer what is collected; this page and [json-schema.md](json-schema.md) are the documentation for that.
- **Access.** Only the endpoint team reads the folder; devices can only write (see the table above).
- **Sharing outside the team** (vendor, Microsoft support, GitHub issue): share a **redacted** copy only.

### Redaction
```cmd
IntunePolicyCompare.exe --redact report.json                 → report.redacted.json
IntunePolicyCompare.exe --redact \\fs01\IntuneReports$       → \\fs01\IntuneReports$\redacted\report-001.redacted.json …
IntuneClientReport.exe --collect --redact                    → only a redacted report is written
```
In the report GUI: **Save redacted copy…**.

| Replaced | Placeholder |
|---|---|
| computer name | `DEVICE-01` |
| serial number | `SERIAL-01` |
| Entra device id, enrollment id, tenant id, Entra user id | `00000000-0000-0000-0000-000000000001` |
| UPN and any e-mail address | `user01@example.invalid` |
| user SID (`S-1-5-21-…`, `S-1-12-1-…`) | `S-1-5-21-0-0-0-1001` |
| user profile folder (`C:\Users\<name>\`) | `C:\Users\user01\` |
| tenant name | `TENANT-01` |

- The values found in identity fields are also replaced wherever else they appear in the report (error messages, paths). Values shorter than 4 characters are only replaced in their own field.
- Redacting a folder uses one mapping for all files: the same user or tenant gets the same placeholder in every file, so the matrix and the compare still line up. File names are numbered, so they don't reveal device names. The mapping is not saved anywhere.
- Settings, values, sources, app and policy ids, error codes and hardware models stay, so the redacted report is still useful for diagnosis.
- Redaction is pattern based. **Review the file before you share it**: free text from third-party software can contain other personal data.
