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
| `Errors` | array | `LastSeen`, `Count`, `Log`, `Id`, `Level`, `Message` (grouped by Id + message) |
| `Win32Apps` | array | `User`, `AppId`, `EnforcementState`, `ErrorCode`, `Result` |
| `Scripts` | array | `User`, `PolicyId`, `Result`, `ErrorCode`, `LastExecution` |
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
| `State` | `OK` / `Conflict` / `Error` | Conflict = several providers with different values; Error/Conflict also from Graph setting states |
| `User` | `S-1-5-21-…` | SID for user scope, empty for device |

## Baseline files
Written by Intune Policy Compare ("Save A as baseline" or `--save-baseline`). Same sections (`AppliedPolicies`, `Conflicts`, `Win32Apps`, `Scripts`, `Enrollments`, `GraphPolicyStates`, `EntraJoin`, `CoManagement`, `Hardware`) with all values as text and every name on the ignore list removed, plus:

```json
"Baseline": { "Name": "Golden device", "Created": "2026-12-03 10:00:00", "Note": "..." }
```
