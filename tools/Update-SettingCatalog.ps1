<#
.SYNOPSIS
    Downloads the Intune Settings Catalog definitions from Microsoft Graph into data/settings-catalog.json.

.DESCRIPTION
    Calls GET /beta/deviceManagement/configurationSettings once (all pages) and writes id, name,
    displayName, description, baseUri, offsetUri and keywords of every setting definition.
    The definitions are Microsoft's catalog, the same in every tenant: the file contains no tenant
    data and can be committed. Build the EXE afterwards - the file is embedded so the setting search
    works offline.

    Needs the Microsoft.Graph.Authentication module and the delegated permission
    DeviceManagementConfiguration.Read.All (any Intune read-only role is enough).

.PARAMETER OutFile
    Target file. Default: ..\data\settings-catalog.json next to this script.

.PARAMETER PolicyCspOnly
    Keep only Policy CSP settings (./Device|User/Vendor/MSFT/Policy/...), the ones the client
    report reads from PolicyManager. Makes the file and the EXE much smaller.

.PARAMETER MaxDescriptionLength
    Descriptions are cut to this length (default 400) to keep the EXE small.

.EXAMPLE
    .\Update-SettingCatalog.ps1
.EXAMPLE
    .\Update-SettingCatalog.ps1 -PolicyCspOnly; ..\build.cmd

.NOTES
    Author : MisterModernWork
    Version: 1.0.0 (2026-12-03)
    Requires: Windows PowerShell 5.1 or PowerShell 7, Microsoft.Graph.Authentication
#>
[CmdletBinding()]
param(
    [string]$OutFile = (Join-Path $PSScriptRoot '..\data\settings-catalog.json'),
    [switch]$PolicyCspOnly,
    [int]$MaxDescriptionLength = 400
)

$ErrorActionPreference = 'Stop'
Import-Module Microsoft.Graph.Authentication
if (-not (Get-MgContext)) { Connect-MgGraph -Scopes 'DeviceManagementConfiguration.Read.All' -NoWelcome }

$uri = 'https://graph.microsoft.com/beta/deviceManagement/configurationSettings?$select=id,name,displayName,description,baseUri,offsetUri,keywords'
$items = [System.Collections.Generic.List[object]]::new()
$page = 0
while ($uri) {
    $page++
    Write-Progress -Activity 'Settings Catalog' -Status "Page $page, $($items.Count) definitions"
    $resp = Invoke-MgGraphRequest -Method GET -Uri $uri -OutputType PSObject
    foreach ($s in $resp.value) { $items.Add($s) }
    $uri = $resp.'@odata.nextLink'
}
Write-Progress -Activity 'Settings Catalog' -Completed

$settings = foreach ($s in $items) {
    $path = "$($s.baseUri)$($s.offsetUri)"
    if ($PolicyCspOnly -and $path -notmatch '^\./(Device|User)/Vendor/MSFT/Policy/') { continue }
    $desc = "$($s.description)" -replace '\s+', ' '
    if ($desc.Length -gt $MaxDescriptionLength) { $desc = $desc.Substring(0, $MaxDescriptionLength - 1) + '…' }
    [ordered]@{
        id          = "$($s.id)"
        name        = "$($s.name)"
        displayName = "$($s.displayName)"
        description = $desc.Trim()
        baseUri     = "$($s.baseUri)"
        offsetUri   = "$($s.offsetUri)"
        keywords    = @($s.keywords | Where-Object { $_ } | ForEach-Object { "$_" })
    }
}
$settings = @($settings | Sort-Object { $_.id })

$doc = [ordered]@{
    source    = 'Microsoft Graph beta/deviceManagement/configurationSettings (Intune Settings Catalog definitions, no tenant data)'
    generated = (Get-Date -Format 'yyyy-MM-dd')
    count     = $settings.Count
    settings  = $settings
}
$json = $doc | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutFile), $json, [Text.UTF8Encoding]::new($false))
Write-Host "Wrote $($settings.Count) setting definitions to $OutFile" -ForegroundColor Green
