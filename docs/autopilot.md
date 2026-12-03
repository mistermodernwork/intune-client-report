# Windows Autopilot, device preparation and event log errors

Every report (GUI **Run report**, `IntuneClientReport.exe --collect`, or the script) collects the Autopilot state and the important Windows event log errors automatically. Nothing to switch on.

## Tab "Autopilot / ESP"
Each row has `Area`, `Check`, `Value`, `State` (OK / Info / Warning / Error), `Reason` and `Hint`.

| Area | What is checked | Source on the device |
|---|---|---|
| Deployment | Autopilot profile present, deployment type | `HKLM\SOFTWARE\Microsoft\Provisioning\Diagnostics\Autopilot` |
| Profile | tenant, profile name, join type, download date, tenant matched, OOBE settings (decoded `CloudAssignedOobeConfig`) | same key; profile name and join type from the profile cache `AutopilotDDSZTDFile.json` (not documented) |
| Device preparation | Windows version (Windows 11 24H2, or 22H2/23H2 with KB5035942), edition, join type (Microsoft Entra join only) | OS build, `dsregcmd /status` |
| Device | TPM ready and version (self-deploying, pre-provisioning, device association need TPM 2.0) | `Win32_Tpm` |
| ESP: device preparation | install state of the Intune Management Extension / ConfigMgr client (1 not installed, 2 not required, 3 completed, 4 error) | `HKLM\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking\Device\DevicePreparation\PolicyProviders` |
| ESP: device setup / account setup | every Win32 app the ESP tracked, with name, state and the latest IME log error of the app | `…\EnrollmentStatusTracking\Device\Setup\Apps\Tracking\Sidecar`, `…\<user SID>\Setup\…` |
| ESP | phases skipped by `SkipDeviceStatusPage` / `SkipUserStatusPage` | `HKLM\SOFTWARE\Microsoft\Enrollments\<id>\FirstSync` |
| Intune (Graph) | registered in Windows Autopilot, group tag, profile assignment, enrollment state, last contact | only with a Graph sign-in (below) |

### Autopilot (v1) or device preparation (v2)?
A device that downloaded an Autopilot profile is registered with Windows Autopilot, and the profile wins over a device preparation policy (unless the device is associated). Device preparation doesn't use the Enrollment Status Page and doesn't need registration. Windows doesn't record "this was a device preparation deployment" in a documented place, so the report says **Autopilot device preparation (indicator)** only when the IME logs mention it, otherwise *not an Autopilot profile deployment*. The reference is Intune › Devices › Monitor › **Windows Autopilot device preparation deployments**. Its failed deployments also have the diagnostics logs collected automatically.

## Tab "Event log errors"
The important errors of the last `-Days` days, grouped with a count, each with `Code`, `Reason` and `Hint`:

| Log | What |
|---|---|
| `ModernDeployment-Diagnostics-Provider/Autopilot` | errors and warnings: 807 *ZtdDeviceIsNotRegistered*, 809/815 no profile, 908 serial/product key mismatch, 171/172 TPM attestation, 100 profile not downloaded yet |
| `ModernDeployment-Diagnostics-Provider/ManagementService`, `Provisioning-Diagnostics-Provider/Admin` | errors |
| `Shell-Core/Operational` | failed OOBE steps (`CloudExperienceHost Web App Event` with *Failed*, *TimedOut* or an `errorCode`), e.g. *ESPDevicePreparation_PolicyProvidersInstallation_TimedOut* = `0x800705B4` |
| `System` | 41 / 6008 unexpected restart, 1001 blue screen, 7 / 51 / 153 / 55 disk and file system, 7000 / 7009 / 7023 / 7031 / 7034 services |
| `Application` | 1000 crash, 1002 hang |
| `BitLocker Management`, `LAPS/Operational`, `WindowsUpdateClient/Operational` | errors (846 = recovery key not backed up to Microsoft Entra ID) |

MDM, Microsoft Entra (AAD) and device registration errors stay in **Errors** (with the CSP path). Enrollment codes such as `0x80180014` (enrollment restriction / reused self-deploying device), `0x801C03EA` (TPM attestation), `0xC1036501` (several MDM configurations), `0x80180018` (license) are in the code table; `IntunePolicyCompare.exe --explain 0x801C03EA` explains them too.

Logs from another device (Event Viewer export, the `.evtx` files of `MdmDiagnosticsTool.exe -area Autopilot -cab …`) can be read without admin rights:

```powershell
.\scripts\Get-IntuneClientReport.ps1 -EventsOnly -EventLogPath C:\Temp\AutopilotLogs -Days 30
```

## Online information without a client secret
A device can't read Intune data from Microsoft Graph with its own identity: the Intune APIs accept a signed-in user (delegated) or an app (application permissions, which need a secret, certificate or managed identity). The report therefore uses a **delegated sign-in with the Microsoft Graph PowerShell app**. No app registration, no client secret, and only the rights of the person who signs in:

| | |
|---|---|
| GUI | **Resolve policy names via Graph** (sign-in window) or **Sign in with code on another device** |
| Headless | `IntuneClientReport.exe --collect --graph` or `--devicecode` (interactive, not as SYSTEM) |
| Script | `-ResolveWithGraph` or `-UseDeviceCode` |

With **device code**, the code appears in the log. The admin signs in on their own phone or PC at `https://microsoft.com/devicelogin`, so no admin credentials are typed on the user's device. Conditional Access can block the device code flow; then use the normal sign-in. Scopes (read only): `DeviceManagementConfiguration.Read.All`, `DeviceManagementManagedDevices.Read.All`, `DeviceManagementServiceConfig.Read.All`. The module `Microsoft.Graph.Authentication` must be installed.

## Limits
- ESP tracking data exists only on devices that ran the Enrollment Status Page; device preparation doesn't use it.
- The profile cache `AutopilotDDSZTDFile.json` and the device preparation indicator are not documented by Microsoft and can change.
- Old events roll over: for a deployment from weeks ago, raise **Event days** or read the exported logs with `-EventLogPath`.
