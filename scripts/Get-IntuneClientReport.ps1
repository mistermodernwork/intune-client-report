<#
.SYNOPSIS
    "gpresult for Intune" – local client report of MDM/Intune policies, providers, conflicts,
    failures, Entra join/PRT state, IME apps/scripts and hardware info.

.DESCRIPTION
    Runs locally (as admin) on a Windows 10/11 client. Produces an HTML report and a JSON file.
    What the client knows locally:
      - Every CSP setting applied (PolicyManager\current) and which enrollment/provider set it
      - Settings written by multiple providers or also by GPO  -> conflict candidates
      - MDM event log errors, IME Win32 app and script results
    Intune policy NAMES are not stored locally. Use -ResolveWithGraph to add per-policy state
    (incl. conflict/error per setting) from Microsoft Graph.

.PARAMETER OutputPath
    Folder for the report. Default: C:\ProgramData\IntuneClientReport

.PARAMETER Days
    How many days of event logs to scan. Default: 7

.PARAMETER ResolveWithGraph
    Connect to Graph (Microsoft.Graph.Authentication) and pull device configuration states.
    Required scope: DeviceManagementConfiguration.Read.All, DeviceManagementManagedDevices.Read.All

.PARAMETER IncludeMdmDiag
    Also run MdmDiagnosticsTool.exe and save the native MDMDiagReport next to the report.

.PARAMETER CatalogPath
    Settings catalog JSON (tools/Update-SettingCatalog.ps1) for friendly names and descriptions.
    Default: ..\data\settings-catalog.json next to the script. IntuneClientReport.exe passes its
    embedded copy. Without a catalog the report has no FriendlyName/Description.

.EXAMPLE
    .\Get-IntuneClientReport.ps1 -IncludeMdmDiag
.EXAMPLE
    .\Get-IntuneClientReport.ps1 -ResolveWithGraph -Days 14

.NOTES
    Author : MisterModernWork
    Version: 1.0.0 (2026-12-03)
    Requires: Windows PowerShell 5.1+ / PowerShell 7, run as administrator
#>
[CmdletBinding()]
param(
    [string]$OutputPath = "$env:ProgramData\IntuneClientReport",
    [int]$Days = 7,
    [switch]$ResolveWithGraph,
    [switch]$IncludeMdmDiag,
    [string]$CatalogPath = (Join-Path $PSScriptRoot '..\data\settings-catalog.json'),
    [switch]$NoOpen
)

#region Helpers
function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Get-RegValueList {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return @() }
    $item = Get-ItemProperty -Path $Path -ErrorAction SilentlyContinue
    if (-not $item) { return @() }
    $item.PSObject.Properties |
        Where-Object { $_.Name -notmatch '^PS(Path|ParentPath|ChildName|Drive|Provider)$' } |
        ForEach-Object { [pscustomobject]@{ Name = $_.Name; Value = $_.Value } }
}
function ConvertTo-ReportDate {
    # Dates as plain text, so Windows PowerShell and PowerShell 7 read the JSON the same way.
    param($Value)
    if ($Value -is [datetime]) { return $Value.ToString('yyyy-MM-dd HH:mm:ss') }
    return $Value
}
function ConvertTo-HtmlSection {
    param([string]$Title, $Data, [string]$Note)
    $body = if ($null -eq $Data -or @($Data).Count -eq 0) { '<p class="muted">No entries.</p>' }
            else { ($Data | ConvertTo-Html -Fragment) -join "`n" }
    $n = if ($Note) { "<p class='muted'>$Note</p>" } else { '' }
    "<h2>$Title</h2>$n$body"
}
#endregion

if (-not (Test-IsAdmin)) { throw 'Run this script as administrator.' }
$null = New-Item -ItemType Directory -Path $OutputPath -Force
$stamp  = Get-Date -Format 'yyyyMMdd-HHmmss'
$report = [ordered]@{}
Write-Host "Collecting Intune client report for $env:COMPUTERNAME ..." -ForegroundColor Cyan

#region 1. Device / hardware
$cs   = Get-CimInstance Win32_ComputerSystem
$os   = Get-CimInstance Win32_OperatingSystem
$bios = Get-CimInstance Win32_BIOS
$cpu  = Get-CimInstance Win32_Processor | Select-Object -First 1
$tpm  = try { Get-Tpm -ErrorAction Stop } catch { $null }
$sb   = try { Confirm-SecureBootUEFI -ErrorAction Stop } catch { 'Unsupported/Legacy' }
$bl   = try { Get-BitLockerVolume -MountPoint $env:SystemDrive -ErrorAction Stop } catch { $null }
$disk = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$env:SystemDrive'"
$def  = try { Get-MpComputerStatus -ErrorAction Stop } catch { $null }
$ubr  = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').UBR
$dv   = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').DisplayVersion

$report.Hardware = [pscustomobject]@{
    ComputerName   = $env:COMPUTERNAME
    Manufacturer   = $cs.Manufacturer
    Model          = $cs.Model
    SerialNumber   = $bios.SerialNumber
    BIOSVersion    = $bios.SMBIOSBIOSVersion
    CPU            = $cpu.Name
    RAM_GB         = [math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
    OS             = "$($os.Caption) $dv (Build $($os.BuildNumber).$ubr)"
    LastBoot       = ConvertTo-ReportDate $os.LastBootUpTime
    SystemDiskFree = "{0:N1} / {1:N1} GB" -f ($disk.FreeSpace/1GB), ($disk.Size/1GB)
    TPMReady       = if ($tpm) { $tpm.TpmReady } else { 'n/a' }
    SecureBoot     = $sb
    BitLocker      = if ($bl) { "$($bl.ProtectionStatus) / $($bl.VolumeStatus) / $($bl.EncryptionMethod)" } else { 'n/a' }
    DefenderRTP    = if ($def) { $def.RealTimeProtectionEnabled } else { 'n/a' }
    DefenderSigAge = if ($def) { "$($def.AntivirusSignatureAge) days" } else { 'n/a' }
    DefenderMode   = if ($def) { $def.AMRunningMode } else { 'n/a' }
}
#endregion

#region 2. Entra ID join state (dsregcmd)
$ds = @{}
(dsregcmd /status) | ForEach-Object {
    if ($_ -match '^\s*([A-Za-z0-9]+)\s*:\s*(.*)$') { $ds[$matches[1]] = $matches[2].Trim() }
}
$report.EntraJoin = [pscustomobject]@{
    AzureAdJoined        = $ds.AzureAdJoined
    DomainJoined         = $ds.DomainJoined
    EnterpriseJoined     = $ds.EnterpriseJoined
    DeviceId             = $ds.DeviceId
    TenantName           = $ds.TenantName
    AzureAdPrt           = $ds.AzureAdPrt
    AzureAdPrtUpdateTime = $ds.AzureAdPrtUpdateTime
    MdmUrl               = $ds.MdmUrl
    DeviceAuthStatus     = $ds.DeviceAuthStatus
    TpmProtected         = $ds.TpmProtected
}
$issues = [System.Collections.Generic.List[object]]::new()
if ($ds.AzureAdJoined -ne 'YES')  { $issues.Add([pscustomobject]@{Area='Entra';Severity='High';Issue='Device is not Entra (hybrid) joined'}) }
if ($ds.AzureAdPrt    -ne 'YES')  { $issues.Add([pscustomobject]@{Area='Entra';Severity='Medium';Issue='No Primary Refresh Token for current user (SSO/CA issues likely)'}) }
if ($ds.DeviceAuthStatus -and $ds.DeviceAuthStatus -ne 'SUCCESS') { $issues.Add([pscustomobject]@{Area='Entra';Severity='High';Issue="DeviceAuthStatus = $($ds.DeviceAuthStatus)"}) }
#endregion

#region 3. MDM enrollments
$enrollments = Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Enrollments' -ErrorAction SilentlyContinue | ForEach-Object {
    $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
    if ($p.ProviderID) {
        [pscustomobject]@{
            EnrollmentId   = $_.PSChildName
            ProviderID     = $p.ProviderID
            UPN            = $p.UPN
            EnrollmentType = $p.EnrollmentType
            EnrollmentState= $p.EnrollmentState
            DiscoveryUrl   = $p.DiscoveryServiceFullURL
        }
    }
}
$report.Enrollments = @($enrollments)
$intuneEnroll = $enrollments | Where-Object ProviderID -eq 'MS DM Server'
if (-not $intuneEnroll) { $issues.Add([pscustomobject]@{Area='MDM';Severity='High';Issue='No Intune (MS DM Server) enrollment found'}) }

# Co-management (SCCM) workloads
$ccm = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\CCM' -ErrorAction SilentlyContinue
$cmw = try { (Get-CimInstance -Namespace root\ccm\InvAgt -ClassName CCM_System -ErrorAction Stop).CoManagementFlags } catch { $null }
$report.CoManagement = [pscustomobject]@{
    SCCMClientInstalled = [bool](Get-Service ccmexec -ErrorAction SilentlyContinue)
    CoManagementFlags   = $cmw
    Note                = 'Flags bitmask: 1=CompliancePolicy 2=ResourceAccess 4=DeviceConfig 8=WUfB 16=EP 32=ClientApps 64=O365 128=Inventory? (verify per CM version)'
}
#endregion

#region 4. Applied CSP policies + providers + conflicts
$pmRoot   = 'HKLM:\SOFTWARE\Microsoft\PolicyManager'
$enrollMap = @{}; $enrollments | ForEach-Object { $enrollMap[$_.EnrollmentId] = $_.ProviderID }

# Settings catalog (offline) for friendly names: Scope/Area/Setting -> entry, unique name -> entry
$catByPath = @{}; $catByName = @{}
if ($CatalogPath -and (Test-Path -LiteralPath $CatalogPath)) {
    $catJson = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $CatalogPath)) | ConvertFrom-Json
    $catItems = if ($catJson -is [Array]) { $catJson } else { $catJson.settings }
    foreach ($c in @($catItems)) {
        if ("$($c.baseUri)$($c.offsetUri)" -match '^\./(Device|User)/Vendor/MSFT/Policy/Config/([^/]+)/([^/]+)$') {
            $k = "$($Matches[1])/$($Matches[2])/$($Matches[3])".ToLowerInvariant()
            if (-not $catByPath.ContainsKey($k)) { $catByPath[$k] = $c }
        }
        if ($c.name) {
            $nk = "$($c.name)".ToLowerInvariant()
            if ($catByName.ContainsKey($nk)) { $catByName[$nk] = $null } else { $catByName[$nk] = $c }
        }
    }
    Write-Host "Settings catalog: $(@($catItems).Count) definitions" -ForegroundColor DarkGray
}
function Find-CatalogSetting {
    param([string]$Scope, [string]$Area, [string]$Setting)
    $k = "$Scope/$Area/$Setting".ToLowerInvariant()
    if ($catByPath.ContainsKey($k)) { return $catByPath[$k] }
    $nk = $Setting.ToLowerInvariant()
    if ($catByName.ContainsKey($nk)) { return $catByName[$nk] }
    return $null
}

# Scopes: device plus every user SID with MDM policies (PolicyManager\current\<SID>)
$scopes = @([pscustomobject]@{ Scope = 'Device'; Key = 'device'; User = '' })
$scopes += @(Get-ChildItem "$pmRoot\current" -ErrorAction SilentlyContinue | Where-Object PSChildName -match '^S-1-5-21-' |
    ForEach-Object { [pscustomobject]@{ Scope = 'User'; Key = $_.PSChildName; User = $_.PSChildName } })

$applied = foreach ($sc in $scopes) {
    foreach ($area in Get-ChildItem "$pmRoot\current\$($sc.Key)" -ErrorAction SilentlyContinue) {
        foreach ($v in Get-RegValueList $area.PSPath) {
            if ($v.Name -match '_(ProviderSet|WinningProvider|LastWrite)$' -or $v.Name -match '_ADMXInstanced') { continue }
            [pscustomobject]@{ Scope = $sc.Scope; User = $sc.User; Area = $area.PSChildName; Setting = $v.Name; Value = "$($v.Value)" }
        }
    }
}

# Which providers wrote each setting (device: default\Device, user: default\<SID>)
$providerWrites = foreach ($prov in Get-ChildItem "$pmRoot\Providers" -ErrorAction SilentlyContinue) {
    foreach ($sc in $scopes) {
        $sub = if ($sc.Scope -eq 'Device') { 'default\Device' } else { "default\$($sc.Key)" }
        foreach ($area in Get-ChildItem (Join-Path $prov.PSPath $sub) -ErrorAction SilentlyContinue) {
            foreach ($v in Get-RegValueList $area.PSPath) {
                if ($v.Name -match '_(ProviderSet|LastWrite)$') { continue }
                [pscustomobject]@{
                    Scope    = $sc.Scope
                    User     = $sc.User
                    Provider = $prov.PSChildName
                    Source   = if ($enrollMap[$prov.PSChildName]) { $enrollMap[$prov.PSChildName] } else { 'Local/Other' }
                    Area     = $area.PSChildName
                    Setting  = $v.Name
                    Value    = "$($v.Value)"
                }
            }
        }
    }
}
$writesByKey = @{}
foreach ($w in $providerWrites) {
    $k = "$($w.Scope)|$($w.User)|$($w.Area)|$($w.Setting)".ToLowerInvariant()
    if (-not $writesByKey.ContainsKey($k)) { $writesByKey[$k] = [System.Collections.Generic.List[object]]::new() }
    $writesByKey[$k].Add($w)
}

# Conflict type A: same setting from multiple providers with different values
$conflicts = [System.Collections.Generic.List[object]]::new()
$conflictKeys = @{}
$providerWrites | Group-Object Scope, User, Area, Setting | Where-Object { $_.Count -gt 1 } | ForEach-Object {
    $vals = $_.Group.Value | Sort-Object -Unique
    if (@($vals).Count -gt 1) {
        $g = $_.Group[0]
        $conflictKeys["$($g.Scope)|$($g.User)|$($g.Area)|$($g.Setting)".ToLowerInvariant()] = $true
        $conflicts.Add([pscustomobject]@{
            Type    = 'Multiple MDM providers'
            Scope   = $g.Scope
            Area    = $g.Area
            Setting = $g.Setting
            Detail  = ($_.Group | ForEach-Object { "$($_.Source)=$($_.Value)" }) -join ' | '
        })
    }
}

$appliedOut = foreach ($a in $applied) {
    $k = "$($a.Scope)|$($a.User)|$($a.Area)|$($a.Setting)".ToLowerInvariant()
    $w = if ($writesByKey.ContainsKey($k)) { $writesByKey[$k] } else { @() }
    $cat = Find-CatalogSetting $a.Scope $a.Area $a.Setting
    [pscustomobject]@{
        Scope        = $a.Scope
        Area         = $a.Area
        Setting      = $a.Setting
        Value        = $a.Value
        Sources      = (@($w | ForEach-Object Source) | Sort-Object -Unique) -join ', '
        CspPath      = "./$($a.Scope)/Vendor/MSFT/Policy/Config/$($a.Area)/$($a.Setting)"
        FriendlyName = if ($cat) { "$($cat.displayName)" } else { '' }
        Description  = if ($cat) { "$($cat.description)" } else { '' }
        PolicyName   = ''
        State        = if ($conflictKeys.ContainsKey($k)) { 'Conflict' } else { 'OK' }
        User         = $a.User
        CatalogId    = if ($cat) { "$($cat.id)" } else { '' }
    }
}
$appliedOut = @($appliedOut | Sort-Object Scope, Area, Setting)

# Conflict type B: GPO vs MDM on the same areas (most common in hybrid/co-managed)
$mdmWinsOverGp = (Get-ItemProperty "$pmRoot\current\device\ControlPolicyConflict" -ErrorAction SilentlyContinue).MDMWinsOverGP
$gpoChecks = @(
    @{ Area='Update';             Gpo='HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' }
    @{ Area='Defender';           Gpo='HKLM:\SOFTWARE\Policies\Microsoft\Windows Defender' }
    @{ Area='BitLocker';          Gpo='HKLM:\SOFTWARE\Policies\Microsoft\FVE' }
    @{ Area='DeliveryOptimization';Gpo='HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization' }
    @{ Area='Firewall';           Gpo='HKLM:\SOFTWARE\Policies\Microsoft\WindowsFirewall' }
    @{ Area='LocalPoliciesSecurityOptions'; Gpo='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' }
    @{ Area='Browser';            Gpo='HKLM:\SOFTWARE\Policies\Microsoft\Edge' }
    @{ Area='PassportForWork';    Gpo='HKLM:\SOFTWARE\Policies\Microsoft\PassportForWork' }
)
foreach ($c in $gpoChecks) {
    $mdmHas = $applied | Where-Object { $_.Scope -eq 'Device' -and $_.Area -eq $c.Area }
    $gpoVals = Get-RegValueList $c.Gpo
    if ($mdmHas -and $gpoVals) {
        $conflicts.Add([pscustomobject]@{
            Type    = 'GPO + MDM overlap'
            Scope   = 'Device'
            Area    = $c.Area
            Setting = "$(@($mdmHas).Count) MDM / $(@($gpoVals).Count) GPO values"
            Detail  = "GPO path $($c.Gpo); MDMWinsOverGP=$mdmWinsOverGp. Verify which wins (Update: WU workload in SCCM?)"
        })
    }
}
$report.Conflicts = @($conflicts)
if ($conflicts.Count) { $issues.Add([pscustomobject]@{Area='Policy';Severity='Medium';Issue="$($conflicts.Count) potential policy conflicts"}) }
#endregion

#region 5. MDM / Entra / IME errors from event logs
$since = (Get-Date).AddDays(-$Days)
$logs = @(
    'Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Admin',
    'Microsoft-Windows-AAD/Operational',
    'Microsoft-Windows-User Device Registration/Admin'
)
$events = foreach ($l in $logs) {
    try {
        Get-WinEvent -FilterHashtable @{ LogName = $l; Level = 1,2,3; StartTime = $since } -MaxEvents 200 -ErrorAction Stop |
            Select-Object TimeCreated, @{n='Log';e={$l.Split('-')[-1]}}, Id, LevelDisplayName,
                          @{n='Message';e={ ($_.Message -split "`n")[0..2] -join ' ' }}
    } catch { Write-Verbose "No events in $l : $($_.Exception.Message)" }
}
# Deduplicate: same ID+message → count
$report.Errors = @($events | Group-Object Id, Message | ForEach-Object {
    $f = $_.Group | Sort-Object TimeCreated -Descending | Select-Object -First 1
    [pscustomobject]@{ LastSeen=$f.TimeCreated; Count=$_.Count; Log=$f.Log; Id=$f.Id; Level=$f.LevelDisplayName; Message=$f.Message }
} | Sort-Object LastSeen -Descending | ForEach-Object { $_.LastSeen = ConvertTo-ReportDate $_.LastSeen; $_ })
#endregion

#region 6. Intune Management Extension – Win32 apps & scripts
$imeRoot = 'HKLM:\SOFTWARE\Microsoft\IntuneManagementExtension'
$apps = foreach ($u in Get-ChildItem "$imeRoot\Win32Apps" -ErrorAction SilentlyContinue | Where-Object PSChildName -match '^S-1-|^0{8}') {
    foreach ($a in Get-ChildItem $u.PSPath -ErrorAction SilentlyContinue | Where-Object PSChildName -match '^[0-9a-f\-]{36}') {
        $msg = (Get-ItemProperty $a.PSPath -ErrorAction SilentlyContinue).EnforcementStateMessage
        if (-not $msg) {
            $sub = Get-ChildItem $a.PSPath -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($sub) { $msg = (Get-ItemProperty $sub.PSPath -ErrorAction SilentlyContinue).EnforcementStateMessage }
        }
        $j = try { $msg | ConvertFrom-Json } catch { $null }
        [pscustomobject]@{
            User             = $u.PSChildName
            AppId            = $a.PSChildName
            EnforcementState = $j.EnforcementState
            ErrorCode        = $j.ErrorCode
            Result           = switch ($j.EnforcementState) { 1000 {'Installed'} 1003 {'Received'} 2000 {'In progress'} 3000 {'Requirements not met'} 4000 {'Not applicable'} 5000 {'Error'} 5999 {'Error'} default {"$($j.EnforcementState)"} }
        }
    }
}
$report.Win32Apps = @($apps)
$failedApps = @($apps | Where-Object { $_.EnforcementState -ge 5000 })
if ($failedApps.Count) { $issues.Add([pscustomobject]@{Area='Apps';Severity='Medium';Issue="$($failedApps.Count) Win32 app(s) in error state"}) }

$scripts = foreach ($u in Get-ChildItem "$imeRoot\Policies" -ErrorAction SilentlyContinue) {
    foreach ($s in Get-ChildItem $u.PSPath -ErrorAction SilentlyContinue) {
        $p = Get-ItemProperty $s.PSPath -ErrorAction SilentlyContinue
        [pscustomobject]@{ User=$u.PSChildName; PolicyId=$s.PSChildName; Result=$p.Result; ErrorCode=$p.ErrorCode; LastExecution=(ConvertTo-ReportDate $p.LastUpdatedTimeUtc) }
    }
}
$report.Scripts = @($scripts)
$imeSvc = Get-Service IntuneManagementExtension -ErrorAction SilentlyContinue
if (-not $imeSvc) { $issues.Add([pscustomobject]@{Area='IME';Severity='Low';Issue='Intune Management Extension not installed'}) }
elseif ($imeSvc.Status -ne 'Running') { $issues.Add([pscustomobject]@{Area='IME';Severity='Medium';Issue="IME service is $($imeSvc.Status)"}) }

# Last MDM sync
$lastSync = Get-ScheduledTask -TaskPath '\Microsoft\Windows\EnterpriseMgmt\*' -ErrorAction SilentlyContinue |
    Where-Object TaskName -match 'Schedule #3|Schedule to run OMADMClient by client' |
    ForEach-Object { (Get-ScheduledTaskInfo $_).LastRunTime } | Sort-Object -Descending | Select-Object -First 1
$report.LastMdmSync = ConvertTo-ReportDate $lastSync
if ($lastSync -and $lastSync -lt (Get-Date).AddDays(-1)) { $issues.Add([pscustomobject]@{Area='MDM';Severity='Medium';Issue="Last MDM sync $lastSync (> 24h)"}) }
#endregion

#region 7. Optional – Graph: policy names + per-setting conflict/error
if ($ResolveWithGraph) {
    try {
        Import-Module Microsoft.Graph.Authentication -ErrorAction Stop
        Connect-MgGraph -Scopes 'DeviceManagementConfiguration.Read.All','DeviceManagementManagedDevices.Read.All' -NoWelcome
        $aadId = $ds.DeviceId
        $md = (Invoke-MgGraphRequest -Method GET -Uri "https://graph.microsoft.com/beta/deviceManagement/managedDevices?`$filter=azureADDeviceId eq '$aadId'").value | Select-Object -First 1
        if ($md) {
            $states = (Invoke-MgGraphRequest -Method GET -Uri "https://graph.microsoft.com/beta/deviceManagement/managedDevices/$($md.id)/deviceConfigurationStates").value
            $report.GraphPolicyStates = @($states | ForEach-Object {
                $bad = $_.settingStates | Where-Object { $_.state -in 'conflict','error' }
                [pscustomobject]@{
                    PolicyName = $_.displayName
                    State      = $_.state
                    Platform   = $_.platformType
                    Problems   = ($bad | ForEach-Object { "$($_.settingName)=$($_.state)" }) -join '; '
                }
            })

            # Policy name per applied setting: match settingStates on catalog id, setting name or display name
            $byKey = @{}
            foreach ($st in $states) {
                foreach ($ss in @($st.settingStates)) {
                    foreach ($key in @($ss.setting, $ss.settingName, $ss.settingInstanceId) | Where-Object { $_ }) {
                        $lk = "$key".ToLowerInvariant()
                        if (-not $byKey.ContainsKey($lk)) { $byKey[$lk] = [System.Collections.Generic.List[object]]::new() }
                        $byKey[$lk].Add([pscustomobject]@{ Policy = $st.displayName; State = "$($ss.state)" })
                    }
                }
            }
            foreach ($row in $appliedOut) {
                $hits = foreach ($key in @($row.CatalogId, $row.Setting, $row.FriendlyName, "$($row.Area)/$($row.Setting)") | Where-Object { $_ }) {
                    $lk = "$key".ToLowerInvariant()
                    if ($byKey.ContainsKey($lk)) { $byKey[$lk] }
                }
                if ($hits) {
                    $row.PolicyName = (@($hits | ForEach-Object Policy) | Sort-Object -Unique) -join '; '
                    if ($hits | Where-Object State -eq 'error') { $row.State = 'Error' }
                    elseif ($hits | Where-Object State -eq 'conflict') { $row.State = 'Conflict' }
                }
            }
            $report.GraphCompliance = $md.complianceState
        } else { Write-Warning 'Device not found in Intune via Graph.' }
    } catch { Write-Warning "Graph lookup failed: $_" }
}
#endregion

#region 8. Optional native MDM diagnostics
if ($IncludeMdmDiag) {
    $diag = Join-Path $OutputPath "MDMDiag-$stamp"
    Start-Process MdmDiagnosticsTool.exe -ArgumentList "-out `"$diag`"" -Wait -WindowStyle Hidden
    $report.MdmDiagPath = $diag
}
#endregion

#region Output
$report.AppliedPolicies = @($appliedOut | Select-Object Scope, Area, Setting, Value, Sources, CspPath, FriendlyName, Description, PolicyName, State, User)
$report.Issues = @($issues)
$json = Join-Path $OutputPath "IntuneClientReport-$env:COMPUTERNAME-$stamp.json"
$html = Join-Path $OutputPath "IntuneClientReport-$env:COMPUTERNAME-$stamp.html"
$report | ConvertTo-Json -Depth 6 | Set-Content $json -Encoding UTF8

$css = @'
<style>
body{font-family:Segoe UI,Arial;margin:24px;color:#1f2328;background:#fafafa}
h1{color:#0078d4}h2{border-bottom:2px solid #0078d4;padding-bottom:4px;margin-top:32px}
table{border-collapse:collapse;font-size:12px;width:100%;background:#fff}
th{background:#0078d4;color:#fff;text-align:left;padding:6px}td{border-bottom:1px solid #ddd;padding:5px;vertical-align:top}
tr:hover td{background:#eef6fc}.muted{color:#666;font-size:12px}
</style>
'@
$sections = @(
    "<h1>Intune Client Report – $env:COMPUTERNAME</h1><p class='muted'>Generated $(Get-Date) · Events: last $Days days</p>"
    ConvertTo-HtmlSection 'Summary / Issues'   $issues
    ConvertTo-HtmlSection 'Hardware & Security' $report.Hardware
    ConvertTo-HtmlSection 'Entra ID Join'      $report.EntraJoin
    ConvertTo-HtmlSection 'MDM Enrollments'    $report.Enrollments "Last MDM sync: $lastSync"
    ConvertTo-HtmlSection 'Co-Management'      $report.CoManagement
    ConvertTo-HtmlSection 'Conflicts'          $conflicts
    if ($report.GraphPolicyStates) { ConvertTo-HtmlSection 'Intune Policies (Graph)' $report.GraphPolicyStates }
    ConvertTo-HtmlSection 'Errors (MDM / AAD / Device Registration)' $report.Errors
    ConvertTo-HtmlSection 'Win32 Apps (IME)'   $apps
    ConvertTo-HtmlSection 'PowerShell Scripts (IME)' $scripts
    ConvertTo-HtmlSection 'Applied CSP Policies' ($report.AppliedPolicies | Select-Object Scope, Area, Setting, FriendlyName, Value, Sources, PolicyName, State) 'Source = enrollment that wrote the value. Intune policy names: run with -ResolveWithGraph.'
)
"<html><head><meta charset='utf-8'><title>Intune Report $env:COMPUTERNAME</title>$css</head><body>$($sections -join "`n")</body></html>" |
    Set-Content $html -Encoding UTF8

Write-Host "`nIssues found: $($issues.Count)" -ForegroundColor $(if ($issues.Count) {'Yellow'} else {'Green'})
$issues | Format-Table -AutoSize
Write-Host "HTML: $html`nJSON: $json" -ForegroundColor Cyan
if (-not $NoOpen) { Start-Process $html }
Write-Output "JSONPATH=$json"
Write-Output "HTMLPATH=$html"
#endregion
