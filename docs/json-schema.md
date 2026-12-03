# Report JSON schema

Written by `scripts/Get-IntuneClientReport.ps1` (`ConvertTo-Json -Depth 6`, UTF-8). All list sections are JSON arrays; older reports may contain a single object instead of a one-element array, and the readers accept both. Dates are text `yyyy-MM-dd HH:mm:ss` (local time of the device).

Sample files with dummy data: [`tests/samples/`](../tests/samples).

| Section | Kind | Columns / properties |
|---|---|---|
| `Hardware` | object | `ComputerName`, `Manufacturer`, `Model`, `SerialNumber`, `BIOSVersion`, `CPU`, `RAM_GB`, `OS`, `LastBoot`, `SystemDiskFree`, `TPMReady`, `SecureBoot`, `BitLocker`, `DefenderRTP`, `DefenderSigAge`, `DefenderMode` |
| `EntraJoin` | object | `AzureAdJoined`, `DomainJoined`, `EnterpriseJoined`, `DeviceId`, `TenantName`, `AzureAdPrt`, `AzureAdPrtUpdateTime`, `MdmUrl`, `DeviceAuthStatus`, `TpmProtected` (from `dsregcmd /status`) |
| `Enrollments` | array | `EnrollmentId`, `ProviderID` (`MS DM Server` = Intune), `UPN`, `EnrollmentType`, `EnrollmentState`, `DiscoveryUrl` |
| `CoManagement` | object | `SCCMClientInstalled`, `CoManagementFlags`, `Note` |
| `AppliedPolicies` | array | see below |
| `Conflicts` | array | `Type` (`Multiple MDM providers` / `GPO + MDM overlap`), `Scope`, `Area`, `Setting`, `Detail` |
| `Errors` | array | `LastSeen`, `Count`, `Log`, `Id`, `Level`, `Scope`, `Area`, `Setting`, `FriendlyName`, `CspPath`, `Command`, `Result` (hex), `SyncML`, `Reason`, `Hint`, `Source`, `Message` (grouped by Id + CSP path + result). Older reports have only `LastSeen` … `Level` and `Message`. |
| `ImeErrors` | array | `LastSeen`, `Count`, `Log` (IME log name), `Component`, `Level` (`Error`/`Warning`), `AppId`, `Name`, `Code` (hex HRESULT or exit code), `Reason`, `Hint`, `Message` (grouped by log + app + code + message) |
| `EventErrors` | array | `LastSeen`, `Count`, `Log` (`Autopilot`, `Provisioning`, `Shell-Core`, `System`, `Application`, `BitLocker`, `LAPS`, `WindowsUpdate`, …), `Id`, `Level` (`Critical`/`Error`/`Warning`), `Provider`, `Code` (hex), `Reason`, `Hint`, `Message` (first line; grouped by log + id + code + message) |
| `Autopilot` | array | `Area` (`Deployment`, `Profile`, `Device preparation`, `Device`, `ESP: …`, `Intune (Graph)`), `Check`, `Value`, `State` (`OK`/`Info`/`Warning`/`Error`), `Reason`, `Hint` |
| `AutopilotProfile` | object | raw profile values: `CloudAssignedTenantId`, `CloudAssignedTenantDomain`, `AadTenantId`, `TenantMatched`, `IsAutopilotDisabled`, `CloudAssignedOobeConfig`, `DeploymentProfileName`, `PolicyDownloadDate` |
| `Compliance` | array | `Check` (Graph `windows10CompliancePolicy` property, e.g. `bitLockerEnabled`), `Value` (what the device has), `Met` (`True`/`False`/empty = unknown), `Detail` |
| `Win32Apps` | array | `User`, `AppId`, `Name` (from the IME log, may be empty), `EnforcementState`, `ErrorCode`, `Result` (state family), `Reason`, `Hint`, `Applicability`, `LogDetail` (latest IME log error for the app) |
| `Scripts` | array | `User`, `PolicyId`, `Result`, `ErrorCode`, `Reason`, `Hint`, `LastExecution`, `LogDetail` |
| `GraphPolicyStates` | array | only with `-ResolveWithGraph`: `PolicyName`, `State`, `Platform`, `Problems` |
| `GraphCompliance` | string | only with `-ResolveWithGraph` |
| `LastMdmSync` | string | last run of the MDM sync task |
| `MdmDiagPath` | string | only with `-IncludeMdmDiag` |
| `Issues` | array | `Area`, `Severity` (`High`/`Medium`/`Low`), `Issue` |

## AppliedPolicies
| Column | Example | Notes |
|---|---|---|
| `Scope` | `Device` / `User` | User = `PolicyManager\current\<UserSID>` |
| `Area` | `Camera` | Policy CSP area |
| `Setting` | `AllowCamera` | Policy CSP setting |
| `Value` | `0` | as stored in the registry |
| `Sources` | `MS DM Server` | providers that wrote the value (`Local/Other` = not an enrollment) |
| `CspPath` | `./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera` | |
| `FriendlyName` | `Allow Camera` | Settings Catalog display name (empty if not in the catalog) |
| `Description` | | Settings Catalog description |
| `PolicyName` | `WIN - Device Restrictions` | with `-ResolveWithGraph`, matched on catalog id, setting name or display name |
| `State` | `OK` / `Conflict` / `Error` | Conflict = several providers with different values; Error = a failure event for the same CSP path; Error/Conflict also from Graph setting states |
| `LastError` | `0x86000002 OMA-DM: target node not found …` | result and reason of the last failure for this CSP path |
| `User` | `S-1-5-21-…` | SID for user scope, empty for device |

## Added when reading (policy exports)
Not stored in the JSON: the GUIs and the CLI add them when a `policies` folder is present ([local-diagnostics.md](local-diagnostics.md)).

| Where | Columns |
|---|---|
| `AppliedPolicies` | `PolicyName` (merged with Graph names), `Expected` (`Policy=value; …`), `ConflictReason`; `State` = `Conflict` when policies set different values |
| `Errors` | `PolicyName` |
| `Compliance` | `PolicyName`, `Required`, `State` (`OK` / `Error`) |
| `PolicyMap` (tab **Policies (local)**) | `Policy`, `Type`, `Settings`, `Applied`, `Different`, `Errors`, `Missing`, `Conflicts`, `File` |

## Baseline files
Written by Intune Policy Compare ("Save A as baseline" or `--save-baseline`). Same sections (`AppliedPolicies`, `Conflicts`, `Win32Apps`, `Scripts`, `Enrollments`, `GraphPolicyStates`, `Compliance`, `EntraJoin`, `CoManagement`, `Hardware`) with all values as text and every name on the ignore list removed, plus:

```json
"Baseline": { "Name": "Golden device", "Created": "2026-12-03 10:00:00", "Note": "..." }
```
