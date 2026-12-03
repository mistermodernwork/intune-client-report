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
      - Why a setting failed: CSP URI, command, result code, SyncML status, reason and next step
      - Compliance checks as Intune names them (BitLocker, Secure Boot, TPM, firewall, AV, OS version)
      - Windows Autopilot / device preparation: profile, requirements, Enrollment Status Page tracking
      - Important event log errors (Autopilot, OOBE, provisioning, crashes, disk, services, updates,
        BitLocker, LAPS), each with a reason
    Intune policy NAMES are not stored on the device. Without any sign-in: put the policies'
    "Export JSON" files into a 'policies' folder next to IntuneClientReport.exe (see docs). Or use
    -ResolveWithGraph for per-policy state from Microsoft Graph (needs a sign-in).

.PARAMETER OutputPath
    Folder for the report. Default: C:\ProgramData\IntuneClientReport

.PARAMETER Days
    How many days of event logs to scan. Default: 7

.PARAMETER ResolveWithGraph
    Connect to Graph (Microsoft.Graph.Authentication) and pull device configuration states.
    Required scope: DeviceManagementConfiguration.Read.All, DeviceManagementManagedDevices.Read.All,
    DeviceManagementServiceConfig.Read.All (Autopilot registration). Delegated sign-in with the Microsoft
    Graph PowerShell app: no app registration and no client secret.

.PARAMETER UseDeviceCode
    Like -ResolveWithGraph, but sign in with a device code on another device (phone, admin PC):
    no credentials are typed on the device that is being checked.

.PARAMETER IncludeMdmDiag
    Also run MdmDiagnosticsTool.exe and save the native MDMDiagReport next to the report.

.PARAMETER ErrorCodesPath
    Result code table (data/mdm-error-codes.json) for Errors.Reason / Hint. IntuneClientReport.exe
    passes its embedded copy. Without it, reasons come from the Windows message for the code.

.PARAMETER ImeLogPath
    Folder with the Intune Management Extension logs (default %ProgramData%\Microsoft\IntuneManagementExtension\Logs).
    Errors and failure codes from all IME logs (IntuneManagementExtension, AppWorkload, AgentExecutor,
    HealthScripts, ...) of the last -Days days go to ImeErrors, with Reason and Hint.

.PARAMETER ImeLogOnly
    Only read the IME logs and write { ImeErrors, AppNames } as JSON to stdout. No admin check, no files.
    Example: .\Get-IntuneClientReport.ps1 -ImeLogOnly -ImeLogPath C:\Temp\IMELogs -Days 30

.PARAMETER EventLogPath
    Read the event logs from a folder instead of this device: .evtx files (Event Viewer export,
    MdmDiagnosticsTool output) or .json files (Get-WinEvent | Select-Object LogName, Id, Level,
    ProviderName, TimeCreated, Message | ConvertTo-Json).

.PARAMETER EventsOnly
    Only write { EventErrors } as JSON to stdout (live logs or -EventLogPath). No admin check, no files.
    Example: .\Get-IntuneClientReport.ps1 -EventsOnly -EventLogPath C:\Temp\AutopilotLogs -Days 30

.PARAMETER CatalogPath
    Settings catalog JSON (tools/Update-SettingCatalog.ps1) for friendly names and descriptions.
    Default: ..\data\settings-catalog.json next to the script. IntuneClientReport.exe passes its
    embedded copy. Without a catalog the report has no FriendlyName/Description.

.EXAMPLE
    .\Get-IntuneClientReport.ps1 -IncludeMdmDiag
.EXAMPLE
    .\Get-IntuneClientReport.ps1 -ResolveWithGraph -Days 14
.EXAMPLE
    .\Get-IntuneClientReport.ps1 -UseDeviceCode

.NOTES
    Author : MisterModernWork
    Version: 1.4.0 (2026-12-03)
    Requires: Windows PowerShell 5.1+ / PowerShell 7, run as administrator
#>
[CmdletBinding()]
param(
    [string]$OutputPath = "$env:ProgramData\IntuneClientReport",
    [int]$Days = 7,
    [switch]$ResolveWithGraph,
    [switch]$IncludeMdmDiag,
    [string]$CatalogPath,
    [string]$ErrorCodesPath,
    [string]$ImeLogPath = (Join-Path $env:ProgramData 'Microsoft\IntuneManagementExtension\Logs'),
    [switch]$ImeLogOnly,
    [string]$EventLogPath,
    [switch]$EventsOnly,
    [switch]$UseDeviceCode,
    [switch]$NoOpen
)

# Defaults here, not in param(): Windows PowerShell 5.1 leaves $PSScriptRoot empty in parameter defaults with -File.
$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $CatalogPath) { $CatalogPath = Join-Path $scriptDir '..\data\settings-catalog.json' }
if (-not $ErrorCodesPath) { $ErrorCodesPath = Join-Path $scriptDir '..\data\mdm-error-codes.json' }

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

#region Result codes and Intune Management Extension logs (no admin needed: also used by -ImeLogOnly)
$errCodes = $null
if ($ErrorCodesPath -and (Test-Path -LiteralPath $ErrorCodesPath)) {
    $errCodes = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $ErrorCodesPath)) | ConvertFrom-Json
}
function ConvertFrom-HexText { param([string]$Text) [Convert]::ToUInt32(($Text -replace '^0x', ''), 16) }
function Get-TableEntry {
    param($Table, [string]$Key)
    if (-not $Table) { return $null }
    $p = $Table.PSObject.Properties | Where-Object { $_.Name -eq $Key } | Select-Object -First 1
    if ($p) { return $p.Value }
    return $null
}
function Get-ErrorReason {
    # Mirrors IntuneTools.Shared.ErrorCodes.Explain(uint): installer exit code (0-65535), documented code,
    # SyncML status (Intune: 0x87D10000 + status), code family, then the Windows message for the code.
    param([uint32]$Code)
    $hex = '0x{0:X8}' -f $Code
    $syncml = $null; $meaning = ''; $hint = ''
    if ($errCodes) {
        if ($Code -le 65535) {
            $x = Get-TableEntry $errCodes.exitCodes "$Code"
            if ($x) { return [pscustomobject]@{ SyncML = $null; Reason = "$($x.meaning)"; Hint = "$($x.hint)"; Kind = 'exitcode' } }
        }
        foreach ($r in @($errCodes.syncmlRanges)) {
            if ($Code -ge (ConvertFrom-HexText $r.first) -and $Code -le (ConvertFrom-HexText $r.last)) { $syncml = [int]($Code - (ConvertFrom-HexText $r.base)) }
        }
        $known = Get-TableEntry $errCodes.codes $hex
        if ($known) { return [pscustomobject]@{ SyncML = $syncml; Reason = "$($known.meaning)"; Hint = "$($known.hint)"; Kind = 'table' } }
        if ($null -ne $syncml) {
            $s = Get-TableEntry $errCodes.syncml "$syncml"
            if ($s) { return [pscustomobject]@{ SyncML = $syncml; Reason = "SyncML ${syncml}: $($s.meaning)"; Hint = "$($s.hint)"; Kind = 'syncml' } }
        }
        $fam = @($errCodes.facilities) | Where-Object { ($Code -band (ConvertFrom-HexText $_.mask)) -eq (ConvertFrom-HexText $_.value) } | Select-Object -First 1
        if ($fam) { $meaning = "$($fam.meaning)"; $hint = "$($fam.hint)" }
    }
    $kind = if ($meaning) { 'facility' } else { 'windows' }
    # HRESULT_FROM_WIN32 (0x8007xxxx): the Win32 code is in the low word
    $lookup = if (($Code -band 4294901760) -eq 2147942400) { [int]($Code -band 0xFFFF) } else { [BitConverter]::ToInt32([BitConverter]::GetBytes($Code), 0) }
    $win = ([ComponentModel.Win32Exception]::new($lookup)).Message
    if ($win -and $win -notmatch '^Unknown error') { $meaning = ("$meaning " + $win.Trim().TrimEnd('.') + '.').Trim() }
    if (-not $meaning) {
        $kind = 'unknown'
        $meaning = if ($Code -le 65535) { "Exit code $Code (defined by the installer or script)." } else { 'Unknown code.' }
    }
    [pscustomobject]@{ SyncML = $syncml; Reason = $meaning; Hint = $hint; Kind = $kind }
}
function Get-ImeErrorReason {
    # Mirrors IntuneTools.Shared.ErrorCodes.ExplainImeMessage: result code in the text, known message
    # pattern, .NET exception, else the area and the message itself.
    param([string]$Message)
    $code = $null; $codeText = ''
    if ($Message -match '0x([0-9A-Fa-f]{8})\b') { $code = ConvertFrom-HexText $Matches[1]; $codeText = '0x{0:X8}' -f $code }
    elseif ($Message -match '(?i)(lpExitCode|exit ?code|return ?code|error ?code|result ?code|hresult)\s*(?:is|=|:)?\s*\(?(-?\d{1,11})\b') {
        $n = [int64]$Matches[2]
        if ($n -ge 0 -and $n -le 65535) { $code = [uint32]$n; $codeText = "$n" }
        elseif ($n -ge -2147483648 -and $n -le 4294967295) { $code = [uint32]($n -band 4294967295); $codeText = '0x{0:X8}' -f $code }
    }
    $why = if ($null -ne $code) { Get-ErrorReason $code } else { $null }
    $pat = $null
    if ($errCodes) { $pat = @($errCodes.imeLogPatterns) | Where-Object { $Message -match "(?i)$($_.pattern)" } | Select-Object -First 1 }
    $exType = ''; $exText = ''
    if ($Message -cmatch '([A-Za-z_][\w\.]*Exception)(?::\s*([^\r\n]{1,200}))?') { $exType = $Matches[1].Split('.')[-1]; $exText = "$($Matches[2])".Trim() }

    $source = if ($why) { 'code' } elseif ($pat) { 'pattern' } elseif ($exType) { 'exception' } else { 'text' }
    if ($why -and $why.Kind -in 'exitcode', 'table', 'syncml') { $reason = $why.Reason; $hint = if ($why.Hint) { $why.Hint } elseif ($pat) { "$($pat.hint)" } else { '' } }
    elseif ($pat) { $reason = "$($pat.meaning)"; if ($why) { $reason += " ($codeText`: $($why.Reason))" }; $hint = if ($pat.hint) { "$($pat.hint)" } elseif ($why) { $why.Hint } else { '' } }
    elseif ($why) { $reason = $why.Reason; $hint = $why.Hint }
    elseif ($exType) { $reason = if ($exText) { "$exText ($exType)" } else { $exType }; $hint = '' }
    else {
        $tag = if ($Message -match '^\s*\[([^\]]+)\]') { $Matches[1] } else { '' }
        $area = switch -Regex ($tag) { 'Win32App' { 'Win32 app' } 'PowerShell|AgentExecutor' { 'PowerShell script' } '^HS|Health' { 'Remediation script' } default { 'Intune Management Extension' } }
        $short = (($Message -replace '^\s*(\[[^\]]*\]\s*)+', '') -replace '\s+', ' ').Trim()
        if ($short.Length -gt 200) { $short = $short.Substring(0, 200) + '…' }
        $reason = "$area error: $short"; $hint = ''
    }
    if ($null -eq $hint) { $hint = '' }
    [pscustomobject]@{ Code = $codeText; Reason = "$reason"; Hint = "$hint"; Source = $source; IsSuccess = ($why -and $why.Kind -eq 'exitcode' -and $code -in 0, 1707, 3010, 1641) }
}
function Read-ImeLogEntry {
    # CMTrace format: <![LOG[message]LOG]!><time="HH:mm:ss.fff" date="M-d-yyyy" component="..." type="1|2|3" ...>
    # Messages may span lines. The IME keeps its logs open: read with FileShare ReadWrite.
    param([string]$Folder, [datetime]$Since, [hashtable]$AppNames)
    $names = '^_?(IntuneManagementExtension|AppWorkload|AppActionProcessor|AgentExecutor|HealthScripts|ClientHealth|ClientCertCheck|DeviceHealthMonitoring|Sensor|Win32AppInventory)(-\d{8}-\d{6})?\.log$'
    $tail = [regex]'\]LOG\]!><time="(?<t>\d{1,2}:\d{2}:\d{2})[^"]*"\s+date="(?<d>\d{1,2}-\d{1,2}-\d{4})"\s+component="(?<c>[^"]*)"[^>]*?type="(?<ty>\d)"'
    foreach ($f in Get-ChildItem -LiteralPath $Folder -Filter '*.log' -ErrorAction SilentlyContinue | Where-Object Name -match $names) {
        $log = ($f.BaseName -replace '^_', '') -replace '-\d{8}-\d{6}$', ''
        try {
            $fs = [IO.FileStream]::new($f.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
            $sr = [IO.StreamReader]::new($fs)
            try {
                $buf = $null
                while ($null -ne ($line = $sr.ReadLine())) {
                    $start = $line.IndexOf('<![LOG[')
                    if ($start -ge 0) { $buf = $line.Substring($start + 7) } elseif ($null -ne $buf) { $buf += "`n" + $line } else { continue }
                    $end = $buf.IndexOf(']LOG]!>')
                    if ($end -lt 0) { continue }
                    $msg = $buf.Substring(0, $end); $m = $tail.Match($buf.Substring($end)); $buf = $null
                    if (-not $m.Success) { continue }
                    $i = $msg.IndexOf('Get policies = [')
                    if ($i -ge 0) {
                        # Assign first: Windows PowerShell 5.1 emits a JSON array as one object
                        $policies = try { $msg.Substring($i + 15) | ConvertFrom-Json } catch { $null }
                        foreach ($p in $policies) {
                            if ($p.Id -and $p.Name) { $AppNames["$($p.Id)".ToLowerInvariant()] = "$($p.Name)" }
                        }
                        continue
                    }
                    $time = [datetime]::MinValue
                    if (-not [datetime]::TryParseExact("$($m.Groups['d'].Value) $($m.Groups['t'].Value)", 'M-d-yyyy H:mm:ss', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$time)) { continue }
                    if ($time -lt $Since) { continue }
                    [pscustomobject]@{ Time = $time; Log = $log; Component = $m.Groups['c'].Value; Type = [int]$m.Groups['ty'].Value; Message = $msg.Trim() }
                }
            } finally { $sr.Dispose(); $fs.Dispose() }
        } catch { Write-Verbose "IME log $($f.Name): $($_.Exception.Message)" }
    }
}
function ConvertTo-ImeErrorList {
    # Errors (type 3) always; warnings only with a failure code or an exception; info lines only with a failure code.
    param($Entries, [hashtable]$AppNames, [string[]]$KnownIds)
    $known = @{}; foreach ($k in $KnownIds) { if ($k) { $known[$k.ToLowerInvariant()] = $true } }
    $rows = foreach ($e in $Entries) {
        $why = Get-ImeErrorReason $e.Message
        $hasCode = $why.Code -and -not $why.IsSuccess
        if ($e.Type -eq 3) { $level = 'Error' }
        elseif ($e.Type -eq 2 -and ($hasCode -or $why.Source -eq 'exception')) { $level = 'Warning' }
        elseif ($e.Type -eq 1 -and $hasCode -and $why.Code -match '^(0x8|0xC|[1-9])') { $level = 'Error' }
        else { continue }
        $ids = @([regex]::Matches($e.Message, '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}') | ForEach-Object { $_.Value.ToLowerInvariant() })
        $id = @($ids | Where-Object { $known[$_] -or $AppNames[$_] }) | Select-Object -First 1
        if (-not $id -and $e.Message -match '(?i)(app|policy|script)\s*(id)?\s*[:=]?\s*\(?\s*([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})') { $id = $Matches[3].ToLowerInvariant() }
        $text = ($e.Message -replace '\s+', ' ').Trim()
        if ($text.Length -gt 400) { $text = $text.Substring(0, 400) + '…' }
        [pscustomobject]@{
            Time = $e.Time; Log = $e.Log; Component = $e.Component; Level = $level; AppId = "$id"
            Name = if ($id -and $AppNames[$id]) { $AppNames[$id] } else { '' }
            Code = $why.Code; Reason = $why.Reason; Hint = $why.Hint; Message = $text
            Key = "$($e.Log)|$id|$($why.Code)|" + (($text -replace '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}', '{id}') -replace '\d+', '#')
        }
    }
    @($rows | Group-Object Key | ForEach-Object {
        $f = $_.Group | Sort-Object Time -Descending | Select-Object -First 1
        [pscustomobject]@{
            LastSeen = ConvertTo-ReportDate $f.Time; Count = $_.Count; Log = $f.Log; Component = $f.Component; Level = $f.Level
            AppId = $f.AppId; Name = $f.Name; Code = $f.Code; Reason = $f.Reason; Hint = $f.Hint; Message = $f.Message
        }
    } | Sort-Object LastSeen -Descending | Select-Object -First 300)
}

function Get-EventReason {
    # Reason for an event log entry: known event (log|id, optional provider), failed OOBE step
    # (CloudExperienceHost web app event name), then the result code in the message.
    param([string]$Short, [int]$Id, [string]$Provider, [string]$Message)
    $code = $null; $name = ''
    if ($Message -match "Name:\s*'([^']+)'") { $name = $Matches[1] }
    if ($Message -match '"errorCode"\s*:\s*(-?\d+)') { $code = [uint32]([int64]$Matches[1] -band 4294967295) }
    elseif ($Message -match '0x([0-9A-Fa-f]{8})\b') { $code = ConvertFrom-HexText $Matches[1] }
    if ($null -ne $code -and $code -eq 0) { $code = $null }
    $why = if ($null -ne $code) { Get-ErrorReason $code } else { $null }
    $known = $null
    if ($errCodes) {
        if ($name) { $known = Get-TableEntry $errCodes.oobeEvents $name }
        if (-not $known) {
            $e = Get-TableEntry $errCodes.events "$Short|$Id"
            if ($e -and (-not $e.provider -or $Provider -match "$($e.provider)")) { $known = $e }
        }
    }
    $codeText = if ($null -ne $code) { '0x{0:X8}' -f $code } else { '' }
    $reason = ''; $hint = ''
    if ($known) { $reason = "$($known.reason)"; $hint = "$($known.hint)" }
    elseif ($name) { $reason = "OOBE / Autopilot step failed: $(($name -replace '_', ' ').Trim())." }
    if ($why -and -not ($reason -and $why.Kind -eq 'unknown')) {
        $reason = if ($reason) { "$reason Code ${codeText}: $($why.Reason)" } else { $why.Reason }
        if (-not $hint) { $hint = $why.Hint }
    }
    [pscustomobject]@{ Code = $codeText; Reason = $reason; Hint = "$hint"; StepName = $name }
}

function Read-EventRecord {
    # Live event logs from the table (eventLogs), or a folder with .evtx files (event viewer export,
    # MdmDiagnosticsTool output) or .json files (Get-WinEvent ... | Select LogName, Id, Level, ProviderName, TimeCreated, Message | ConvertTo-Json).
    param([datetime]$Since, [string]$Path)
    if ($Path) {
        foreach ($f in Get-ChildItem -LiteralPath $Path -File -ErrorAction SilentlyContinue) {
            if ($f.Extension -eq '.json') {
                try { $list = [IO.File]::ReadAllText($f.FullName) | ConvertFrom-Json -ErrorAction Stop } catch { Write-Warning "$($f.Name): not a JSON event list ($($_.Exception.Message))"; continue }
                foreach ($r in @($list)) { $r }
            }
            elseif ($f.Extension -eq '.evtx') {
                try { Get-WinEvent -FilterHashtable @{ Path = $f.FullName; StartTime = $Since } -ErrorAction Stop } catch { Write-Verbose "$($f.Name): $($_.Exception.Message)" }
            }
        }
        return
    }
    foreach ($d in @(if ($errCodes) { $errCodes.eventLogs })) {
        $h = @{ LogName = "$($d.log)"; StartTime = $Since }
        if ($d.ids) { $h.Id = [int[]]@($d.ids) } elseif ($d.levels) { $h.Level = [int[]]@($d.levels) }
        $max = if ($d.match) { 3000 } else { 1000 }
        try { Get-WinEvent -FilterHashtable $h -MaxEvents $max -ErrorAction Stop } catch { Write-Verbose "No events in $($d.log): $($_.Exception.Message)" }
    }
}

function ConvertTo-EventErrorList {
    # Important errors from the event logs in the table, grouped (log, id, code, first message line), with a reason.
    param($Records)
    $defs = @{}
    foreach ($d in @(if ($errCodes) { $errCodes.eventLogs })) { $defs["$($d.log)".ToLowerInvariant()] = $d }
    $levelNames = @{ 1 = 'Critical'; 2 = 'Error'; 3 = 'Warning'; 4 = 'Information'; 0 = 'Information' }
    $rows = foreach ($r in @($Records)) {
        if ($null -eq $r) { continue }
        $d = $defs["$($r.LogName)".ToLowerInvariant()]
        if (-not $d) { continue }
        $id = [int]$r.Id; $lvl = [int]$r.Level; $msg = "$($r.Message)"
        if ($d.ids) { if (@($d.ids) -notcontains $id) { continue } }
        elseif ($d.levels -and @($d.levels) -notcontains $lvl) { continue }
        $why = Get-EventReason -Short "$($d.short)" -Id $id -Provider "$($r.ProviderName)" -Message $msg
        if ($d.match) {
            # Only failed steps (a name with Failed / TimedOut / Error, or a non-zero errorCode)
            if ($msg.IndexOf("$($d.match)", [StringComparison]::OrdinalIgnoreCase) -lt 0) { continue }
            if ($why.StepName -notmatch '(?i)fail|timed ?out|timeout|error' -and -not $why.Code) { continue }
            if ($lvl -ge 4 -or $lvl -eq 0) { $lvl = 2 }
        }
        $first = (($msg -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
        if ("$first".Length -gt 300) { $first = "$first".Substring(0, 300) + '…' }
        [pscustomobject]@{
            Time = ConvertTo-ReportDate $r.TimeCreated; Log = "$($d.short)"; Id = $id; Level = $levelNames[$lvl]
            Provider = ("$($r.ProviderName)" -replace '^Microsoft-Windows-', ''); Code = $why.Code; Reason = $why.Reason; Hint = $why.Hint; Message = "$first".Trim()
        }
    }
    @($rows | Group-Object Log, Id, Code, Message | ForEach-Object {
        $f = $_.Group | Sort-Object Time -Descending | Select-Object -First 1
        [pscustomobject]@{
            LastSeen = $f.Time; Count = $_.Count; Log = $f.Log; Id = $f.Id; Level = $f.Level; Provider = $f.Provider
            Code = $f.Code; Reason = $f.Reason; Hint = $f.Hint; Message = $f.Message
        }
    } | Sort-Object LastSeen -Descending | Select-Object -First 300)
}
#endregion

if ($ImeLogOnly) {
    # IME log errors only (helpdesk, tests): no admin check, nothing written; JSON on stdout.
    $names = @{}
    $entries = @(Read-ImeLogEntry -Folder $ImeLogPath -Since (Get-Date).AddDays(-$Days) -AppNames $names)
    [pscustomobject]@{ ImeErrors = @(ConvertTo-ImeErrorList -Entries $entries -AppNames $names -KnownIds @($names.Keys)); AppNames = $names } | ConvertTo-Json -Depth 4
    return
}
if ($EventsOnly) {
    # Important event log errors only (live logs or -EventLogPath): no admin check, nothing written; JSON on stdout.
    [pscustomobject]@{ EventErrors = @(ConvertTo-EventErrorList -Records @(Read-EventRecord -Since (Get-Date).AddDays(-$Days) -Path $EventLogPath)) } | ConvertTo-Json -Depth 4
    return
}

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
        LastError    = ''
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

#region 5. MDM / Entra / IME errors from event logs (structured: CSP URI, command, result code, reason)
function ConvertTo-ErrorRecord {
    # Reads the event's structured data (language independent): CSP URI, enrollment, command, result code.
    param($WinEvent, [string]$LogName)
    $uri = ''; $code = $null; $cmd = ''; $src = ''
    foreach ($p in @($WinEvent.Properties)) {
        $v = $p.Value
        if ($v -is [string]) {
            if (-not $uri -and $v -match '^\s*\(?(\./[^)\s]+)') { $uri = $Matches[1] }
            elseif (-not $src -and $v -match '^\{?([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}?$' -and $enrollMap[$Matches[1]]) { $src = $enrollMap[$Matches[1]] }
            elseif (-not $cmd -and $v -match '^(Add|Replace|Delete|Exec|Get|SetValue|Clear|Copy|Atomic)\b') { $cmd = $v }
            elseif ($null -eq $code -and $v -match '^0x([0-9A-Fa-f]{8})$') { $code = ConvertFrom-HexText $Matches[1] }
        }
        elseif ($null -eq $code -and ($v -is [int] -or $v -is [uint32] -or $v -is [long])) {
            $u = [uint32]([int64]$v -band 4294967295)
            if ($u -ge 2147483648) { $code = $u }
        }
    }
    $msg = "$($WinEvent.Message)"
    if (-not $uri -and $msg -match '\(\s*(\./[^)\s]+)\s*\)') { $uri = $Matches[1] }
    if ($null -eq $code -and $msg -match '0x([0-9A-Fa-f]{8})') { $code = ConvertFrom-HexText $Matches[1] }

    $scope = ''; $area = ''; $setting = ''
    if ($uri -match '^\./(Device|User)/Vendor/MSFT/Policy/(?:Config|Result)/([^/]+)/([^/?]+)') { $scope = $Matches[1]; $area = $Matches[2]; $setting = $Matches[3] }
    elseif ($uri -match '^\./(?:(Device|User)/)?Vendor/MSFT/([^/]+)/(.+)$') { $scope = if ($Matches[1]) { $Matches[1] } else { 'Device' }; $area = $Matches[2]; $setting = $Matches[3] }
    $cat = if ($area -and $setting -and $uri -match '/Policy/') { Find-CatalogSetting -Scope $scope -Area $area -Setting $setting } else { $null }

    $why = if ($null -ne $code) { Get-ErrorReason $code } else { $null }
    $reason = if ($why) { $why.Reason } elseif ($msg -match 'Result:\s*\(([^)]+)\)') { $Matches[1] } else { '' }
    [pscustomobject]@{
        Time         = $WinEvent.TimeCreated
        Log          = $LogName.Split('-')[-1]
        Id           = $WinEvent.Id
        Level        = $WinEvent.LevelDisplayName
        Scope        = $scope
        Area         = $area
        Setting      = $setting
        FriendlyName = if ($cat) { "$($cat.displayName)" } else { '' }
        CspPath      = $uri
        Command      = $cmd
        Result       = if ($null -ne $code) { '0x{0:X8}' -f $code } else { '' }
        SyncML       = if ($why -and $null -ne $why.SyncML) { "$($why.SyncML)" } else { '' }
        Reason       = $reason
        Hint         = if ($why) { $why.Hint } else { '' }
        Source       = $src
        Message      = ($msg -split "`n")[0..2] -join ' '
    }
}

$since = (Get-Date).AddDays(-$Days)
$logs = @(
    'Microsoft-Windows-DeviceManagement-Enterprise-Diagnostics-Provider/Admin',
    'Microsoft-Windows-AAD/Operational',
    'Microsoft-Windows-User Device Registration/Admin'
)
$events = foreach ($l in $logs) {
    try {
        Get-WinEvent -FilterHashtable @{ LogName = $l; Level = 1,2,3; StartTime = $since } -MaxEvents 500 -ErrorAction Stop |
            ForEach-Object { ConvertTo-ErrorRecord -WinEvent $_ -LogName $l }
    } catch { Write-Verbose "No events in $l : $($_.Exception.Message)" }
}
# Deduplicate: same event id + CSP URI + result (or message) -> one row with a count
$report.Errors = @($events | Group-Object Id, CspPath, Result, { if ($_.CspPath) { '' } else { $_.Message } } | ForEach-Object {
    $f = $_.Group | Sort-Object Time -Descending | Select-Object -First 1
    [pscustomobject]@{
        LastSeen = ConvertTo-ReportDate $f.Time; Count = $_.Count; Log = $f.Log; Id = $f.Id; Level = $f.Level
        Scope = $f.Scope; Area = $f.Area; Setting = $f.Setting; FriendlyName = $f.FriendlyName; CspPath = $f.CspPath
        Command = $f.Command; Result = $f.Result; SyncML = $f.SyncML; Reason = $f.Reason; Hint = $f.Hint; Source = $f.Source; Message = $f.Message
    }
} | Sort-Object LastSeen -Descending)

# A setting that is applied but had an error since: mark it, with the reason
$lastErrorByPath = @{}
foreach ($e in $report.Errors) { if ($e.CspPath -and -not $lastErrorByPath.ContainsKey($e.CspPath)) { $lastErrorByPath[$e.CspPath] = $e } }
foreach ($row in $appliedOut) {
    $e = $lastErrorByPath[$row.CspPath]
    if ($e) {
        $row.LastError = "$($e.LastSeen) $($e.Result) $($e.Reason)".Trim()
        if ($row.State -eq 'OK') { $row.State = 'Error' }
    }
}
$failedSettings = @($report.Errors | Where-Object CspPath)
if ($failedSettings.Count) { $issues.Add([pscustomobject]@{Area='Policy';Severity='High';Issue="$($failedSettings.Count) setting(s) failed to apply (see Errors: Reason, Hint)"}) }
#endregion

#region 5b. Compliance checks read locally (names = Intune windows10CompliancePolicy properties)
$compliance = [System.Collections.Generic.List[object]]::new()
function Add-ComplianceCheck {
    param([string]$Check, $Value, $Met, [string]$Detail)
    $compliance.Add([pscustomobject]@{ Check = $Check; Value = "$Value"; Met = if ($null -eq $Met) { '' } else { "$([bool]$Met)" }; Detail = $Detail })
}
$dhaNote = 'Intune reads this through Device Health Attestation at boot: a change counts after the next restart.'
Add-ComplianceCheck 'osVersion' "$($os.Version).$ubr" $null 'Compared with osMinimumVersion / osMaximumVersion.'

$vols = @(try { Get-CimInstance -Namespace 'root\cimv2\Security\MicrosoftVolumeEncryption' -ClassName Win32_EncryptableVolume -ErrorAction Stop } catch { @() })
$osVol = $vols | Where-Object DriveLetter -eq $env:SystemDrive | Select-Object -First 1
Add-ComplianceCheck 'bitLockerEnabled' $(if ($osVol) { "ProtectionStatus=$($osVol.ProtectionStatus)" } else { 'n/a' }) $(if ($osVol) { $osVol.ProtectionStatus -eq 1 } else { $null }) $dhaNote
$fixed = @($vols | Where-Object { $_.VolumeType -in 0, 1 })
Add-ComplianceCheck 'storageRequireEncryption' $(if ($fixed) { ($fixed | ForEach-Object { "$($_.DriveLetter)=$($_.ProtectionStatus)" }) -join ', ' } else { 'n/a' }) $(if ($fixed) { -not ($fixed | Where-Object ProtectionStatus -ne 1) } else { $null }) 'All fixed drives protected (ProtectionStatus 1).'
Add-ComplianceCheck 'secureBootEnabled' $sb $(if ($sb -is [bool]) { $sb } else { $null }) $dhaNote

$bcd = try { bcdedit /enum '{current}' 2>$null } catch { $null }
$ciOff = @($bcd | Where-Object { $_ -match '^\s*(testsigning|nointegritychecks)\s+(Yes|Ja|On|1)\b' })
Add-ComplianceCheck 'codeIntegrityEnabled' $(if ($bcd) { if ($ciOff) { ($ciOff -join '; ').Trim() } else { 'no test signing, integrity checks on' } } else { 'n/a' }) $(if ($bcd) { $ciOff.Count -eq 0 } else { $null }) $dhaNote
Add-ComplianceCheck 'tpmRequired' $(if ($tpm) { "Present=$($tpm.TpmPresent) Ready=$($tpm.TpmReady)" } else { 'n/a' }) $(if ($tpm) { $tpm.TpmPresent -and $tpm.TpmReady } else { $null }) ''

$fw = @(try { Get-NetFirewallProfile -PolicyStore ActiveStore -ErrorAction Stop } catch { @() })
Add-ComplianceCheck 'activeFirewallRequired' $(if ($fw) { ($fw | ForEach-Object { "$($_.Name)=$($_.Enabled)" }) -join ', ' } else { 'n/a' }) $(if ($fw) { -not ($fw | Where-Object { -not $_.Enabled }) } else { $null }) 'All firewall profiles on.'

# Antivirus as Windows Security Center sees it (third-party products count too)
$av = @(try { Get-CimInstance -Namespace root\SecurityCenter2 -ClassName AntiVirusProduct -ErrorAction Stop } catch { @() })
$avOn = @($av | Where-Object { ($_.productState -band 0x1000) -ne 0 })
Add-ComplianceCheck 'antivirusRequired' $(if ($av) { ($av | ForEach-Object { "$($_.displayName)=$(if (($_.productState -band 0x1000) -ne 0) {'on'} else {'off'})" }) -join ', ' } else { 'n/a' }) $(if ($av) { $avOn.Count -gt 0 } else { $null }) 'Registered and enabled in Windows Security Center.'
Add-ComplianceCheck 'defenderEnabled' $(if ($def) { "AMServiceEnabled=$($def.AMServiceEnabled)" } else { 'n/a' }) $(if ($def) { $def.AMServiceEnabled } else { $null }) ''
Add-ComplianceCheck 'rtpEnabled' $(if ($def) { "RealTimeProtectionEnabled=$($def.RealTimeProtectionEnabled)" } else { 'n/a' }) $(if ($def) { $def.RealTimeProtectionEnabled } else { $null }) ''
Add-ComplianceCheck 'antiSpywareRequired' $(if ($def) { "AntispywareEnabled=$($def.AntispywareEnabled)" } else { 'n/a' }) $(if ($def) { $def.AntispywareEnabled } else { $null }) 'Microsoft Defender.'
$sigOld = if ($def -and $def.PSObject.Properties['DefenderSignaturesOutOfDate']) { [bool]$def.DefenderSignaturesOutOfDate } elseif ($def) { $def.AntivirusSignatureAge -gt 1 } else { $null }
Add-ComplianceCheck 'signatureOutOfDate' $(if ($def) { "signature age $($def.AntivirusSignatureAge) day(s)" } else { 'n/a' }) $(if ($null -ne $sigOld) { -not $sigOld } else { $null }) 'Met = security intelligence is up to date.'

$pw = $applied | Where-Object { $_.Scope -eq 'Device' -and $_.Area -eq 'DeviceLock' -and $_.Setting -eq 'DevicePasswordEnabled' } | Select-Object -First 1
Add-ComplianceCheck 'passwordRequired' $(if ($pw) { "DeviceLock/DevicePasswordEnabled=$($pw.Value)" } else { 'not configured by MDM' }) $(if ($pw) { "$($pw.Value)" -eq '0' } else { $null }) 'DevicePasswordEnabled 0 = password required.'
$report.Compliance = @($compliance)
$notMet = @($compliance | Where-Object Met -eq 'False')
if ($notMet.Count) { $issues.Add([pscustomobject]@{Area='Compliance';Severity='Medium';Issue="Not met locally: $(($notMet | ForEach-Object Check) -join ', ')"}) }
#endregion

#region 6. Intune Management Extension – Win32 apps, scripts and log errors (all with a readable reason)
$imeRoot = 'HKLM:\SOFTWARE\Microsoft\IntuneManagementExtension'
$appIds = @(foreach ($u in Get-ChildItem "$imeRoot\Win32Apps" -ErrorAction SilentlyContinue) { Get-ChildItem $u.PSPath -ErrorAction SilentlyContinue | ForEach-Object { $_.PSChildName } })
$scriptIds = @(foreach ($u in Get-ChildItem "$imeRoot\Policies" -ErrorAction SilentlyContinue) { Get-ChildItem $u.PSPath -ErrorAction SilentlyContinue | ForEach-Object { $_.PSChildName } })
# App names are not in the registry; the IME logs contain the app policies ("Get policies = [...]").
$appNames = @{}
$imeEntries = @(Read-ImeLogEntry -Folder $ImeLogPath -Since $since -AppNames $appNames)
$report.ImeErrors = @(ConvertTo-ImeErrorList -Entries $imeEntries -AppNames $appNames -KnownIds ($appIds + $scriptIds))
$lastLogError = @{}
foreach ($e in $report.ImeErrors) { if ($e.AppId -and -not $lastLogError.ContainsKey($e.AppId)) { $lastLogError[$e.AppId] = $e } }
function Get-LogDetail { param([string]$Id) $e = $lastLogError["$Id".ToLowerInvariant()]; if ($e) { "$($e.LastSeen) $($e.Code) $($e.Reason)".Trim() } else { '' } }
function Get-StateText {
    # IME enforcement state (undocumented): exact value from the table, else its family (thousands)
    param($State)
    if ($null -eq $State -or "$State" -eq '') { return '' }
    $t = if ($errCodes) { $errCodes.imeEnforcementStates } else { $null }
    $exact = Get-TableEntry $t "$State"
    if ($exact) { return "$exact" }
    $fam = Get-TableEntry $(if ($t) { $t.families } else { $null }) "$([math]::Floor([double]$State / 1000))"
    if ($fam) { return "$fam" }
    switch ([math]::Floor([double]$State / 1000)) { 1 {'Installed'} 2 {'In progress'} 3 {'Requirements not met'} 5 {'Error'} default {"$State"} }
}

$apps = foreach ($u in Get-ChildItem "$imeRoot\Win32Apps" -ErrorAction SilentlyContinue | Where-Object PSChildName -match '^S-1-|^0{8}') {
    foreach ($a in Get-ChildItem $u.PSPath -ErrorAction SilentlyContinue | Where-Object PSChildName -match '^[0-9a-f\-]{36}') {
        $props = Get-ItemProperty $a.PSPath -ErrorAction SilentlyContinue
        $msg = $props.EnforcementStateMessage; $cmsg = $props.ComplianceStateMessage
        if (-not $msg) {
            $sub = Get-ChildItem $a.PSPath -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($sub) { $sp = Get-ItemProperty $sub.PSPath -ErrorAction SilentlyContinue; $msg = $sp.EnforcementStateMessage; if (-not $cmsg) { $cmsg = $sp.ComplianceStateMessage } }
        }
        $j = try { $msg | ConvertFrom-Json } catch { $null }
        $c = try { $cmsg | ConvertFrom-Json } catch { $null }
        $state = if ($j) { $j.EnforcementState } else { $null }
        $code = if ($j -and $null -ne $j.ErrorCode) { [int64]$j.ErrorCode } else { 0 }
        $why = if ($code -ne 0) { Get-ErrorReason ([uint32]($code -band 4294967295)) } else { $null }
        $applic = if ($c -and $null -ne $c.Applicability) { "$($c.Applicability)" } else { '' }
        $result = Get-StateText $state
        $reason = if ($why) { $why.Reason } elseif ($applic -and $applic -ne '0') { "Not applicable: requirement rules not met on this device (IME applicability $applic)." } elseif ($result -eq 'Error') { 'Failed without an error code: see LogDetail and the IME log errors.' } else { '' }
        [pscustomobject]@{
            User             = $u.PSChildName
            AppId            = $a.PSChildName
            Name             = $appNames["$($a.PSChildName)".ToLowerInvariant()]
            EnforcementState = $state
            ErrorCode        = $code
            Result           = $result
            Reason           = $reason
            Hint             = if ($why) { $why.Hint } else { '' }
            Applicability    = $applic
            LogDetail        = Get-LogDetail $a.PSChildName
        }
    }
}
$report.Win32Apps = @($apps)
$failedApps = @($apps | Where-Object { $_.Result -eq 'Error' })
if ($failedApps.Count) { $issues.Add([pscustomobject]@{Area='Apps';Severity='Medium';Issue="$($failedApps.Count) Win32 app(s) in error state (see Win32 Apps: Reason, Hint)"}) }

$scripts = foreach ($u in Get-ChildItem "$imeRoot\Policies" -ErrorAction SilentlyContinue) {
    foreach ($s in Get-ChildItem $u.PSPath -ErrorAction SilentlyContinue) {
        $p = Get-ItemProperty $s.PSPath -ErrorAction SilentlyContinue
        $code = if ($null -ne $p.ErrorCode -and "$($p.ErrorCode)" -match '^-?\d+$') { [int64]$p.ErrorCode } else { 0 }
        $why = if ($code -ne 0) { Get-ErrorReason ([uint32]($code -band 4294967295)) } else { $null }
        [pscustomobject]@{
            User = $u.PSChildName; PolicyId = $s.PSChildName; Result = $p.Result; ErrorCode = $p.ErrorCode
            Reason = if ($why) { $why.Reason } elseif ("$($p.Result)" -match 'Fail|Error') { 'Failed without an error code: see LogDetail and the IME log errors (AgentExecutor).' } else { '' }
            Hint = if ($why) { $why.Hint } else { '' }
            LastExecution = (ConvertTo-ReportDate $p.LastUpdatedTimeUtc)
            LogDetail = Get-LogDetail $s.PSChildName
        }
    }
}
$report.Scripts = @($scripts)
$imeErrorCount = @($report.ImeErrors | Where-Object Level -eq 'Error').Count
if ($imeErrorCount) { $issues.Add([pscustomobject]@{Area='IME';Severity='Medium';Issue="$imeErrorCount error(s) in the Intune Management Extension logs (see IME log errors: Reason, Hint)"}) }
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

#region 6b. Windows Autopilot / device preparation, Enrollment Status Page, important event log errors
$ap = [System.Collections.Generic.List[object]]::new()
function Add-AutopilotRow {
    param([string]$Area, [string]$Check, $Value, [string]$State = 'Info', [string]$Reason = '', [string]$Hint = '')
    $ap.Add([pscustomobject]@{ Area = $Area; Check = $Check; Value = "$Value"; State = $State; Reason = $Reason; Hint = $Hint })
}

# Profile settings from the Autopilot service (documented: HKLM\SOFTWARE\Microsoft\Provisioning\Diagnostics\Autopilot)
$apReg = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Provisioning\Diagnostics\Autopilot' -ErrorAction SilentlyContinue
$ztdFile = Join-Path $env:windir 'ServiceState\wmansvc\AutopilotDDSZTDFile.json'   # profile cache (not documented)
$ztd = if (Test-Path -LiteralPath $ztdFile) { try { [IO.File]::ReadAllText($ztdFile) | ConvertFrom-Json } catch { $null } } else { $null }
$hasProfile = [bool]($apReg -and "$($apReg.CloudAssignedTenantId)".Trim())
$report.AutopilotProfile = [pscustomobject]@{
    CloudAssignedTenantId     = if ($apReg) { "$($apReg.CloudAssignedTenantId)" } else { '' }
    CloudAssignedTenantDomain = if ($apReg) { "$($apReg.CloudAssignedTenantDomain)" } else { '' }
    AadTenantId               = if ($apReg) { "$($apReg.AadTenantId)" } else { '' }
    TenantMatched             = if ($apReg) { "$($apReg.TenantMatched)" } else { '' }
    IsAutopilotDisabled       = if ($apReg) { "$($apReg.IsAutopilotDisabled)" } else { '' }
    CloudAssignedOobeConfig   = if ($apReg) { "$($apReg.CloudAssignedOobeConfig)" } else { '' }
    DeploymentProfileName     = if ($ztd) { "$($ztd.DeploymentProfileName)" } else { '' }
    PolicyDownloadDate        = if ($ztd) { "$($ztd.PolicyDownloadDate)" } else { '' }
}
if ($hasProfile) {
    Add-AutopilotRow 'Deployment' 'Type' 'Windows Autopilot (deployment profile)' 'OK' 'The device downloaded an Autopilot profile, so it is registered with Windows Autopilot.' 'A registered device runs the Autopilot profile, not a device preparation policy (unless it is associated).'
    Add-AutopilotRow 'Profile' 'Tenant' $apReg.CloudAssignedTenantDomain 'Info'
    if ($ztd -and $ztd.DeploymentProfileName) { Add-AutopilotRow 'Profile' 'Profile name' $ztd.DeploymentProfileName 'Info' '' 'From the profile cache AutopilotDDSZTDFile.json (not documented).' }
    if ($ztd -and $null -ne $ztd.CloudAssignedDomainJoinMethod) {
        Add-AutopilotRow 'Profile' 'Join type' $(if ("$($ztd.CloudAssignedDomainJoinMethod)" -eq '1') { 'Microsoft Entra hybrid join' } else { 'Microsoft Entra join' }) 'Info'
    }
    if ($ztd -and $ztd.PolicyDownloadDate) { Add-AutopilotRow 'Profile' 'Profile downloaded' $ztd.PolicyDownloadDate 'Info' }
    if ("$($apReg.TenantMatched)" -eq '0') { Add-AutopilotRow 'Profile' 'Tenant matched' 'No' 'Error' 'The user signed in to a different tenant than the device is registered with.' 'Sign in with an account of the registration tenant, or register the device in the right tenant.' }
    elseif ("$($apReg.TenantMatched)" -eq '1') { Add-AutopilotRow 'Profile' 'Tenant matched' 'Yes' 'OK' }
    $oobe = 0
    if ([int]::TryParse("$($apReg.CloudAssignedOobeConfig)", [ref]$oobe) -and $oobe -gt 0) {
        $bits = [ordered]@{ 1 = 'SkipCortanaOptIn'; 2 = 'OobeUserNotLocalAdmin'; 4 = 'SkipExpressSettings'; 8 = 'SkipOemRegistration'; 16 = 'SkipEula' }
        $on = @(foreach ($b in $bits.Keys) { if ($oobe -band $b) { $bits[$b] } })
        $rest = $oobe -band (-bnot 31)
        Add-AutopilotRow 'Profile' 'OOBE settings' ((@($on) + $(if ($rest) { "other bits 0x{0:X}" -f $rest })) -join ', ') 'Info' "CloudAssignedOobeConfig = $oobe." 'OobeUserNotLocalAdmin = the user is a standard user.'
    }
}
elseif ($apReg -and "$($apReg.IsAutopilotDisabled)" -eq '1') {
    Add-AutopilotRow 'Deployment' 'Autopilot profile' 'None' 'Info' 'Not registered with Windows Autopilot, or the profile could not be downloaded (network, firewall, timeout) during setup (IsAutopilotDisabled = 1).' 'Not needed for Autopilot device preparation. For an Autopilot profile: register the hardware hash and assign a profile.'
}
else { Add-AutopilotRow 'Deployment' 'Autopilot profile' 'None' 'Info' 'No Autopilot profile on this device.' }

# Device preparation (Autopilot v2): Windows doesn't record it in a documented place. Indicators only.
$dpHint = $null
if (-not $hasProfile -and (Test-Path -LiteralPath $ImeLogPath)) {
    $dpHint = Get-ChildItem -LiteralPath $ImeLogPath -Filter '*.log' -File -ErrorAction SilentlyContinue |
        Select-String -Pattern 'DevicePreparation|device preparation|EnrollmentTimeGrouping' -List -ErrorAction SilentlyContinue | Select-Object -First 1
}
if (-not $hasProfile) {
    if ($dpHint) { Add-AutopilotRow 'Deployment' 'Type' 'Autopilot device preparation (indicator)' 'Info' "The Intune Management Extension log $($dpHint.Filename) mentions device preparation." 'Windows does not record the deployment type in a documented place. The device preparation deployment report in Intune is the reference.' }
    else { Add-AutopilotRow 'Deployment' 'Type' 'Not an Autopilot profile deployment' 'Info' 'Device preparation, Windows enrollment in OOBE or a manual enrollment: the device does not record which.' 'Intune > Devices > Monitor > Windows Autopilot device preparation deployments shows the deployment and its apps/scripts.' }
}

# Requirements for device preparation (documented): Windows 11 24H2+, or 22H2/23H2 with KB5035942 (build 2262x.3374); Entra join only
$build = 0; [void][int]::TryParse("$($os.BuildNumber)", [ref]$build); $ubrN = 0; [void][int]::TryParse("$ubr", [ref]$ubrN)
$osOk = $build -ge 26100 -or ($build -in 22621, 22631 -and $ubrN -ge 3374)
Add-AutopilotRow 'Device preparation' 'Windows version' "$build.$ubrN" $(if ($osOk) { 'OK' } else { 'Warning' }) $(if ($osOk) { '' } else { 'Too old for Autopilot device preparation: needs Windows 11 24H2, or 22H2/23H2 with KB5035942 (build 22621/22631.3374) or later.' }) $(if ($osOk) { '' } else { 'Install the update, or use installation media dated April 2024 or later.' })
if ($os.Caption -match 'Home') { Add-AutopilotRow 'Device preparation' 'Edition' $os.Caption 'Error' 'Windows Home is not supported for Autopilot or Intune enrollment (0x80180022).' 'Upgrade to Pro, Enterprise or Education.' }
$joinText = if ($ds.DomainJoined -eq 'YES' -and $ds.AzureAdJoined -eq 'YES') { 'Microsoft Entra hybrid join' } elseif ($ds.AzureAdJoined -eq 'YES') { 'Microsoft Entra join' } elseif ($ds.DomainJoined -eq 'YES') { 'Active Directory only' } else { 'Not joined' }
Add-AutopilotRow 'Device preparation' 'Join type' $joinText $(if ($joinText -eq 'Microsoft Entra join') { 'OK' } else { 'Warning' }) $(if ($joinText -eq 'Microsoft Entra join') { '' } else { 'Autopilot device preparation supports Microsoft Entra join only.' })
$tpmVer = try { (Get-CimInstance -Namespace 'root/cimv2/Security/MicrosoftTpm' -ClassName Win32_Tpm -ErrorAction Stop).SpecVersion } catch { '' }
$tpmOk = $tpm -and $tpm.TpmReady -and "$tpmVer" -match '^2\.0'
Add-AutopilotRow 'Device' 'TPM' $(if ($tpm) { "Ready=$($tpm.TpmReady) Version=$("$tpmVer".Split(',')[0])" } else { 'not found' }) $(if ($tpmOk) { 'OK' } else { 'Warning' }) $(if ($tpmOk) { '' } else { 'Self-deploying mode, pre-provisioning and device association need TPM 2.0 (ready, not in reduced functionality mode).' })

# Enrollment Status Page tracking (documented: HKLM\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking)
$espRoot = 'HKLM:\SOFTWARE\Microsoft\Windows\Autopilot\EnrollmentStatusTracking'
$provState = @{ 1 = @('Not installed', 'Warning'); 2 = @('Not required', 'OK'); 3 = @('Completed', 'OK'); 4 = @('Error', 'Error') }
$appState  = @{ 1 = @('Not installed', 'Warning'); 2 = @('In progress', 'Warning'); 3 = @('Completed', 'OK'); 4 = @('Error', 'Error') }
$rowsBeforeEsp = $ap.Count
if (Test-Path $espRoot) {
    foreach ($pp in Get-ChildItem "$espRoot\Device\DevicePreparation\PolicyProviders" -ErrorAction SilentlyContinue) {
        $v = (Get-ItemProperty $pp.PSPath -ErrorAction SilentlyContinue).InstallationState
        $st = $provState[[int]$v]; if (-not $st) { continue }
        $what = if ($pp.PSChildName -eq 'Sidecar') { 'Intune Management Extension' } elseif ($pp.PSChildName -eq 'ConfigMgr') { 'Configuration Manager client' } else { $pp.PSChildName }
        $why = switch ([int]$v) {
            1 { "$what didn't install (or didn't start installing) during the ESP device preparation phase." }
            4 { "$what failed to install during the ESP device preparation phase." }
            default { '' }
        }
        $hint = if ([int]$v -in 1, 4) { if ($pp.PSChildName -eq 'ConfigMgr') { 'See %windir%\ccmsetup\Logs\ccmsetup.log; the client must come from Intune and its content from the CMG.' } else { 'Check the IME installation (IME log errors) and network access to Intune.' } } else { '' }
        Add-AutopilotRow 'ESP: device preparation' $what $st[0] $st[1] $why $hint
    }
    $espScopes = @(@{ Area = 'ESP: device setup'; Path = "$espRoot\Device\Setup" })
    foreach ($sid in Get-ChildItem $espRoot -ErrorAction SilentlyContinue | Where-Object PSChildName -match '^S-1-') { $espScopes += @{ Area = 'ESP: account setup'; Path = "$($sid.PSPath)\Setup" } }
    foreach ($scope in $espScopes) {
        foreach ($t in Get-ChildItem "$($scope.Path)\Apps\Tracking\Sidecar" -ErrorAction SilentlyContinue) {
            $v = (Get-ItemProperty $t.PSPath -ErrorAction SilentlyContinue).InstallationState
            $st = $appState[[int]$v]; if (-not $st) { continue }
            $id = if ($t.PSChildName -match '([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})') { $Matches[1].ToLowerInvariant() } else { $t.PSChildName }
            $name = $appNames[$id]; $label = if ($name) { "$name ($id)" } else { $id }
            $why = switch ([int]$v) { 4 { 'The app failed during the ESP; the ESP stops installing apps after a failure.' } 2 { 'Still installing when the data was read (or the ESP ended while it ran).' } 1 { 'Not installed yet.' } default { '' } }
            $hint = if ([int]$v -eq 4) { "See Win32 Apps / IME log errors for this app. $(Get-LogDetail $id)".Trim() } else { '' }
            Add-AutopilotRow $scope.Area "Win32 app $label" $st[0] $st[1] $why $hint
        }
    }
}
if ($ap.Count -eq $rowsBeforeEsp) { Add-AutopilotRow 'ESP' 'Enrollment Status Page' 'No tracking data' 'Info' 'The ESP did not run on this device (device preparation doesn''t use it), or the data was removed.' }
foreach ($en in Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Enrollments' -ErrorAction SilentlyContinue) {
    $fs = Get-ItemProperty "$($en.PSPath)\FirstSync" -ErrorAction SilentlyContinue
    if (-not $fs) { continue }
    foreach ($n in 'SkipDeviceStatusPage', 'SkipUserStatusPage') {
        if ($null -ne $fs.$n -and ([uint32]([int64]$fs.$n -band 4294967295)) -eq 4294967295) {
            Add-AutopilotRow 'ESP' $n 'Skipped' 'Info' $(if ($n -eq 'SkipDeviceStatusPage') { 'The device setup phase was skipped by a custom setting (DMClient FirstSyncStatus).' } else { 'The account setup phase was skipped by a custom setting (DMClient FirstSyncStatus).' })
        }
    }
}

$report.EventErrors = @(ConvertTo-EventErrorList -Records @(Read-EventRecord -Since $since -Path $EventLogPath))
$deployErrors = @($report.EventErrors | Where-Object { $_.Log -in 'Autopilot', 'Provisioning', 'Shell-Core', 'ManagementService' -and $_.Level -in 'Critical', 'Error' })
if ($deployErrors.Count) { $issues.Add([pscustomobject]@{Area='Autopilot';Severity='High';Issue="$($deployErrors.Count) Autopilot / enrollment error(s) (see Event log errors: Reason, Hint)"}) }
$sysErrors = @($report.EventErrors | Where-Object { $_.Log -notin 'Autopilot', 'Provisioning', 'Shell-Core', 'ManagementService' -and $_.Level -in 'Critical', 'Error' })
if ($sysErrors.Count) { $issues.Add([pscustomobject]@{Area='Events';Severity='Medium';Issue="$($sysErrors.Count) important Windows error(s): crashes, disk, services, updates, BitLocker, LAPS (see Event log errors)"}) }
$apBad = @($ap | Where-Object State -eq 'Error')
if ($apBad.Count) { $issues.Add([pscustomobject]@{Area='Autopilot';Severity='High';Issue="$($apBad.Count) Autopilot / ESP check(s) failed (see Autopilot)"}) }
#endregion

#region 7. Optional – Graph: policy names + per-setting conflict/error
if ($ResolveWithGraph -or $UseDeviceCode) {
    try {
        Import-Module Microsoft.Graph.Authentication -ErrorAction Stop
        # Delegated sign-in with the Microsoft Graph PowerShell public client: no app secret. -UseDeviceCode: sign in
        # on another device (phone, admin PC) with the code shown here, so no credentials are typed on this device.
        $scopes = 'DeviceManagementConfiguration.Read.All', 'DeviceManagementManagedDevices.Read.All', 'DeviceManagementServiceConfig.Read.All'
        if ($UseDeviceCode) { Connect-MgGraph -Scopes $scopes -UseDeviceCode -NoWelcome } else { Connect-MgGraph -Scopes $scopes -NoWelcome }
        try {
            # Windows Autopilot registration in the service (hardware hash uploaded, profile assignment, group tag)
            $serial = "$($bios.SerialNumber)".Trim() -replace "'", "''"
            $wad = if ($serial) { (Invoke-MgGraphRequest -Method GET -Uri "https://graph.microsoft.com/beta/deviceManagement/windowsAutopilotDeviceIdentities?`$filter=contains(serialNumber,'$serial')").value | Select-Object -First 1 } else { $null }
            if ($wad) {
                $assign = "$($wad.deploymentProfileAssignmentStatus)"
                Add-AutopilotRow 'Intune (Graph)' 'Registered with Windows Autopilot' 'Yes' 'OK'
                Add-AutopilotRow 'Intune (Graph)' 'Group tag' $wad.groupTag 'Info'
                Add-AutopilotRow 'Intune (Graph)' 'Profile assignment' $assign $(if ($assign -match '^assigned') { 'OK' } elseif ($assign -match 'fail') { 'Error' } else { 'Warning' }) $(if ($assign -notmatch '^assigned') { 'Without an assigned profile the device gets no Autopilot profile in OOBE.' } else { '' }) $(if ($assign -notmatch '^assigned') { 'Add the device to a group that has an Autopilot deployment profile assigned; assignment can take a few minutes.' } else { '' })
                if ($wad.enrollmentState) { Add-AutopilotRow 'Intune (Graph)' 'Enrollment state' $wad.enrollmentState 'Info' }
                if ($wad.lastContactedDateTime) { Add-AutopilotRow 'Intune (Graph)' 'Last contact with Autopilot' $wad.lastContactedDateTime 'Info' }
            }
            else { Add-AutopilotRow 'Intune (Graph)' 'Registered with Windows Autopilot' 'No' 'Info' 'No Autopilot device with this serial number in the tenant.' 'Fine for Autopilot device preparation. For an Autopilot profile, import the hardware hash.' }
        } catch { Write-Warning "Autopilot lookup failed (needs DeviceManagementServiceConfig.Read.All): $_" }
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
$report.Autopilot = @($ap)
$report.AppliedPolicies = @($appliedOut | Select-Object Scope, Area, Setting, Value, Sources, CspPath, FriendlyName, Description, PolicyName, State, LastError, User)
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
    ConvertTo-HtmlSection 'Errors (MDM / AAD / Device Registration)' ($report.Errors | Select-Object LastSeen, Count, Log, Id, Area, Setting, Command, Result, SyncML, Reason, Hint, Source, Message) 'Reason and Hint come from the result code (SyncML status, MDM/Intune code table, Windows message).'
    ConvertTo-HtmlSection 'Windows Autopilot / ESP' $report.Autopilot 'Autopilot profile, device preparation requirements and Enrollment Status Page tracking read on the device. Intune (Graph) rows only with -ResolveWithGraph / -UseDeviceCode.'
    ConvertTo-HtmlSection 'Event log errors' ($report.EventErrors | Select-Object LastSeen, Count, Log, Id, Level, Provider, Code, Reason, Hint, Message) 'Autopilot, provisioning and OOBE failures, crashes, disk, services, updates, BitLocker and LAPS.'
    ConvertTo-HtmlSection 'Compliance (checked locally)' $report.Compliance 'Names are the Intune compliance policy properties. Met = the requirement would be fulfilled if the policy requires it.'
    ConvertTo-HtmlSection 'Win32 Apps (IME)'   $apps
    ConvertTo-HtmlSection 'IME log errors' ($report.ImeErrors | Select-Object LastSeen, Count, Log, Level, Name, AppId, Code, Reason, Hint, Message) 'From the Intune Management Extension logs. Reason: result code, known message, exception or the message itself.' 
    ConvertTo-HtmlSection 'PowerShell Scripts (IME)' $scripts
    ConvertTo-HtmlSection 'Applied CSP Policies' ($report.AppliedPolicies | Select-Object Scope, Area, Setting, FriendlyName, Value, Sources, PolicyName, State, LastError) 'Source = enrollment that wrote the value. Policy names: IntuneClientReport.exe with exported policies in a policies folder, or -ResolveWithGraph.'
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
