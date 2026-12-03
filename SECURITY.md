# Security policy

## Supported versions
Only the latest release gets fixes.

## Reporting a vulnerability
Please **do not open a public issue**. Use [private vulnerability reporting](https://github.com/mistermodernwork/intune-client-report/security/advisories/new) instead. You get an answer within 7 days.

## How the tools handle data
- Both EXEs work **offline**. Nothing is sent anywhere, no telemetry. The only network access is the optional `-ResolveWithGraph` / **Resolve policy names via Graph**, which signs in to Microsoft Graph with your account (read-only).
- **IntuneClientReport.exe** needs admin rights to read the PolicyManager registry, MDM event logs and `dsregcmd`. It writes only to `%ProgramData%\IntuneClientReport` (or `--out`) and to a temporary folder it deletes again.
- **IntunePolicyCompare.exe** runs without admin rights and only reads report files. Live mode starts the collector elevated through a UAC prompt.
- Reports contain device, user and tenant identifiers. Share them with **Save redacted copy…** or `IntunePolicyCompare.exe --redact` (see [docs/deployment.md](docs/deployment.md#data-protection)).

## Verifying a download
Every release lists SHA256 hashes and has a signed build provenance attestation:

```powershell
Get-FileHash .\IntuneClientReport.exe -Algorithm SHA256
gh attestation verify .\IntuneClientReport.exe --repo mistermodernwork/intune-client-report
```

The attestation proves the EXE was built by this repository's release workflow from the tagged commit. The EXEs are not Authenticode-signed yet, so SmartScreen may warn on first start.
