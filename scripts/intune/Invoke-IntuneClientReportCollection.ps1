<#
.SYNOPSIS
    Fleet collection: runs IntuneClientReport.exe headless and delivers the JSON to a share or Azure Blob.

.DESCRIPTION
    Meant for an Intune Remediation (detection script, run as SYSTEM, 64-bit) or a platform script.
    Intune passes no parameters to remediation scripts: edit the defaults in the param() block before you
    upload the script.

    1. Runs  IntuneClientReport.exe --collect [--redact]  (the EXE is deployed first, e.g. as a Win32 app).
    2. Copies the JSON to -Destination (UNC path) and/or uploads it to -BlobContainerUrl with -SasToken.
       One file per device (<computer>.json, or an anonymous id with -Redact) that is overwritten on every
       run, so the folder always holds the current state of the fleet for
       IntunePolicyCompare.exe --folder <share> (matrix) and Find-IntuneSetting.ps1 -Json <share>.
    3. Writes one summary line (shown in the Intune portal as "pre-remediation detection output").

    Exit code 0 = report delivered, 1 = failed (the line says why).

.PARAMETER ExePath
    Path of the deployed IntuneClientReport.exe.

.PARAMETER Destination
    UNC folder for the reports. The computer accounts need write access (Domain Computers: Write,
    no Read/List on the folder), which requires hybrid or AD joined devices.

.PARAMETER BlobContainerUrl
    Azure Blob container URL, e.g. https://<account>.blob.core.windows.net/intune-reports
    For Entra-only devices. Use with -SasToken.

.PARAMETER SasToken
    Container SAS with Create and Write permission only (sp=cw: no read, no list, no delete), HTTPS only,
    with an expiry and ideally bound to a stored access policy so it can be revoked. Without the leading '?'.

.PARAMETER Redact
    Deliver only a redacted report (user, device and tenant identities replaced). The file name is then an
    anonymous, stable id instead of the computer name.

.PARAMETER Days
    Event log days for the collector.

.EXAMPLE
    .\Invoke-IntuneClientReportCollection.ps1 -Destination \\fs01\IntuneReports$

.EXAMPLE
    .\Invoke-IntuneClientReportCollection.ps1 -BlobContainerUrl https://contosoreports.blob.core.windows.net/intune -SasToken 'sv=...&sp=cw&sig=...' -Redact

.NOTES
    Version 1.1.0 · Requires Windows PowerShell 5.1 · Part of https://github.com/mistermodernwork/intune-client-report
#>
[CmdletBinding()]
param(
    [string]$ExePath = "$env:ProgramData\IntuneClientReport\IntuneClientReport.exe",
    [string]$Destination = '',
    [string]$BlobContainerUrl = '',
    [string]$SasToken = '',
    [switch]$Redact,
    [ValidateRange(1, 60)][int]$Days = 7
)

$ErrorActionPreference = 'Stop'

function Get-AnonymousDeviceId {
    # Stable per device, not the computer name: SHA256 of the machine GUID, first 16 hex characters.
    $guid = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name MachineGuid).MachineGuid
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("IntuneClientReport|$guid")) } finally { $sha.Dispose() }
    'device-' + (-join ($hash[0..7] | ForEach-Object { $_.ToString('x2') }))
}

function Get-ReportSummary {
    param([string]$Path)
    try {
        $r = Get-Content $Path -Raw -Encoding UTF8 | ConvertFrom-Json
        $conflicts = @($r.AppliedPolicies | Where-Object { $_.State -eq 'Conflict' }).Count
        "issues=$(@($r.Issues).Count) conflicts=$conflicts errors=$(@($r.Errors).Count) appErrors=$(@($r.Win32Apps | Where-Object { $_.EnforcementState -ge 5000 }).Count)"
    }
    catch { 'summary unavailable' }
}

try {
    if (-not $Destination -and -not $BlobContainerUrl) { throw 'Set -Destination and/or -BlobContainerUrl.' }
    if ($BlobContainerUrl -and -not $SasToken) { throw '-BlobContainerUrl needs -SasToken.' }
    if ($BlobContainerUrl -and $BlobContainerUrl -notmatch '^https://') { throw '-BlobContainerUrl must use https.' }
    if (-not (Test-Path $ExePath)) { throw "IntuneClientReport.exe not found: $ExePath" }

    $work = Join-Path $env:ProgramData 'IntuneClientReport\collect'
    $null = New-Item -ItemType Directory -Path $work -Force
    Get-ChildItem $work -Filter '*.json' -ErrorAction SilentlyContinue | Remove-Item -Force

    $exeArgs = @('--collect', '--out', "`"$work`"", '--days', $Days)
    if ($Redact) { $exeArgs += '--redact' }
    $p = Start-Process -FilePath $ExePath -ArgumentList $exeArgs -Wait -PassThru -WindowStyle Hidden
    $last = Join-Path $work 'IntuneClientReport-last.txt'
    $json = if (Test-Path $last) { (Get-Content $last | Where-Object { $_ -like 'JSONPATH=*' }) -replace '^JSONPATH=', '' }
    if ($p.ExitCode -ne 0 -or -not $json -or -not (Test-Path $json)) {
        throw "collector exit code $($p.ExitCode), see $work\IntuneClientReport-collect.log"
    }

    $name = if ($Redact) { "$(Get-AnonymousDeviceId).json" } else { "$env:COMPUTERNAME.json" }
    $delivered = @()

    if ($Destination) {
        Copy-Item -Path $json -Destination (Join-Path $Destination $name) -Force
        $delivered += 'share'
    }

    if ($BlobContainerUrl) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $uri = '{0}/{1}?{2}' -f $BlobContainerUrl.TrimEnd('/'), $name, $SasToken.TrimStart('?')
        $null = Invoke-RestMethod -Method Put -Uri $uri -InFile $json -ContentType 'application/json; charset=utf-8' `
            -Headers @{ 'x-ms-blob-type' = 'BlockBlob'; 'x-ms-version' = '2021-08-06' } -UseBasicParsing
        $delivered += 'blob'
    }

    Write-Output "OK $name -> $($delivered -join '+') | $(Get-ReportSummary $json)"
    exit 0
}
catch {
    # The SAS token never appears in the message: only the exception text of the failed step.
    $msg = $_.Exception.Message
    if ($SasToken) { $msg = $msg.Replace($SasToken.TrimStart('?'), '<sas>') }
    Write-Output "FAILED: $msg"
    exit 1
}
