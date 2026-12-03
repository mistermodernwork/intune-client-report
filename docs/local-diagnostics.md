# Local diagnostics without a tenant sign-in

On the device you often can't sign in to Graph: no admin credentials on a user's PC, and no app registration with application permissions. Intune Client Report answers the usual questions locally:

| Question | Where | Needs |
|---|---|---|
| Which setting is applied, with which value and from which provider? | **Applied Policies** | nothing (registry `PolicyManager`) |
| Why did a setting fail? (e.g. `0x87D101F4`, *SyncML(500)*) | **Errors**: `Result`, `SyncML`, `Reason`, `Hint` | nothing (MDM event log) |
| Which policy is it, and do two policies conflict? | `PolicyName`, `Expected`, `ConflictReason`, tab **Policies (local)** | policy exports (see below) |
| Why is the device non-compliant? | **Compliance** | nothing; the policy's requirements come from an export |
| Why did a Win32 app fail? | **Win32 Apps**: `Name`, `Reason` | nothing (IME registry and log) |

## Why the device doesn't know policy names
Windows stores applied MDM settings (`HKLM\SOFTWARE\Microsoft\PolicyManager\current`) and the MDM event log per **setting**, not per Intune policy. Intune resolves several policies into one value per setting before sending it, so the policy name never reaches the device. There are two ways to get it back:

1. **Graph** (`-ResolveWithGraph`): needs a sign-in with read permissions in the tenant.
2. **Policy exports** (no sign-in on the device): an admin exports the policies once and puts the JSON files next to the EXE.

## Policy exports
Put the files in a folder named `policies` next to `IntuneClientReport.exe` / `IntunePolicyCompare.exe`, or pick a folder with **Policy exports…** (`--policies <dir>` on the command line).

| Policy type | How to export |
|---|---|
| Settings catalog (configuration, endpoint security, …) | Intune admin center › **Devices › Configuration** › the policy › **…** › **Export JSON** |
| Custom profile (OMA-URI) | Graph Explorer: `GET /beta/deviceManagement/deviceConfigurations/{id}`, save the response |
| Windows compliance policy | Graph Explorer: `GET /beta/deviceManagement/deviceCompliancePolicies/{id}`, save the response |

A file may hold one policy, an array, or a Graph list (`{"value": [...]}`). The exports contain no device or user data: they can live on a share or be shipped with the EXE.

The settings are matched on the CSP path: the setting definition id `device_vendor_msft_policy_config_camera_allowcamera` is `./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera` in lower case with `_` for `/`. Choice values (`…_allowcamera_1`) become the plain value (`1`).

With exports loaded:
- **Applied Policies** gets `PolicyName` (all policies that configure the setting), `Expected` (what each policy sets) and `ConflictReason`. When two policies set different values the row is marked **Conflict**, e.g. *WIN - Camera Pilot sets 1, WIN - Device Restrictions sets 0; device has 0*, and a row *Policies set different values* appears under **Conflicts**.
- **Errors** gets the `PolicyName` of the failed setting.
- **Policies (local)** lists every exported policy: settings, applied, different (the device has another value), errors, missing (not on the device: not assigned, not synced yet, or not applicable), conflicts.
- The search finds policy names: type `WIN - Device Restrictions` to see its settings.

## Error reasons (SyncML)
The collector reads event 404 (and the other MDM failures) from `Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Admin` and splits it into `Scope`, `Area`, `Setting`, `CspPath`, `Command` and `Result`. The table [`data/mdm-error-codes.json`](../data/mdm-error-codes.json) gives `Reason` and `Hint`:

| Result | Meaning |
|---|---|
| `0x87D101F4` = `-2016345612` | Intune's code for **SyncML 500** (0x87D10000 + 500): generic failure; the event's own `Result` for the same CSP URI shows the real error |
| `0x87D10000` + *n* | SyncML status *n* (404 not found, 405 not allowed, 415 wrong type/format, 425 permission denied, 507 atomic failed, …) |
| `0x86000002` | node not found: typo in the OMA-URI or the CSP doesn't exist on this edition/version |
| `0x82B0xxxx` | Policy CSP error: not supported on this edition/version, value out of range, dependency missing |
| `0x87D1FDEE` | lost in conflict resolution: another policy sets a different value |
| `0x87D1041C` | Win32 app installed but not detected: check the detection rule |

Any code can be explained on its own: type it into the search bar of the report (`0x87D101F4`, `-2016345612`, `500`) or run

```cmd
IntunePolicyCompare.exe --explain 0x87D101F4
```

Codes that are not in the table fall back to the code family and to the Windows message for the code.

## Compliance
Intune computes the compliance state in the service. The **Compliance** section checks the same inputs on the device, named like the Graph `windows10CompliancePolicy` properties: `osVersion`, `bitLockerEnabled`, `storageRequireEncryption`, `secureBootEnabled`, `codeIntegrityEnabled`, `tpmRequired`, `activeFirewallRequired`, `antivirusRequired`, `defenderEnabled`, `rtpEnabled`, `antiSpywareRequired`, `signatureOutOfDate`, `passwordRequired`. `Met` says whether the device meets the requirement.

With a compliance policy export, each row also gets `PolicyName`, `Required` and `State` (**Error** = required but not met), and the policy appears in **Policies (local)**.

BitLocker, Secure Boot and code integrity come from Device Health Attestation at boot: after a change, Intune sees the new state only after a restart. The local check is a strong indicator, not the verdict of the service.

## Limits
- Settings that don't land in `PolicyManager` (some endpoint security and ADMX payloads) can't be compared value by value; they still match on the error's CSP path.
- Win32 app names come from the IME log (`IntuneManagementExtension.log`) when it still contains the policy download; otherwise only the app id is shown.
