<#
.SYNOPSIS
    Searches one or many Intune Client Report JSON files for a setting - without the GUI.

.DESCRIPTION
    Same search as the global search bar in IntuneClientReport.exe: matches the technical CSP
    name (AllowCamera, Update/DeferQualityUpdatesPeriodInDays), the Settings Catalog display
    name ("Allow Camera"), the CSP path or catalog keywords, case-insensitive, as a substring
    or (-Exact) as a whole name. With -InValues the value and source are searched too.
    Settings that exist in the catalog but are not set on the device are listed with the
    state NotConfigured.

    Point -Json at a share with many reports to evaluate them centrally.

.PARAMETER Json
    Report JSON file(s), wildcards or folders (all *.json in the folder).

.PARAMETER Name
    Search term.

.PARAMETER Exact
    Match a whole name instead of a part.

.PARAMETER InValues
    Also search values and sources.

.PARAMETER CatalogPath
    Settings catalog JSON. Default: ..\data\settings-catalog.json next to this script.

.PARAMETER NoCatalogHints
    Do not list catalog settings that are not configured.

.PARAMETER AsJson
    Write the results as JSON (all fields) instead of objects.

.EXAMPLE
    .\Find-IntuneSetting.ps1 -Json .\IntuneClientReport-PC-DEMO01.json -Name camera
.EXAMPLE
    .\Find-IntuneSetting.ps1 -Json \\server\reports$ -Name DeferQualityUpdatesPeriodInDays -Exact -NoCatalogHints |
        Format-Table Device, Value, Source, State
.EXAMPLE
    .\Find-IntuneSetting.ps1 -Json .\reports -Name "Quality update deferral" | Out-GridView

.NOTES
    Author : MisterModernWork
    Version: 1.0.0 (2026-12-03)
    Requires: Windows PowerShell 5.1 or PowerShell 7. No admin rights needed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Json,
    [Parameter(Mandatory)][string]$Name,
    [switch]$Exact,
    [switch]$InValues,
    [string]$CatalogPath = (Join-Path $PSScriptRoot '..\data\settings-catalog.json'),
    [switch]$NoCatalogHints,
    [int]$MaxNotConfigured = 50,
    [switch]$AsJson
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Same order, titles and kinds as src/Shared/Sections.cs
$SectionList = @(
    @{ Key = 'Issues';            Title = 'Issues';                  IsArray = $true  }
    @{ Key = 'Conflicts';         Title = 'Conflicts';               IsArray = $true  }
    @{ Key = 'AppliedPolicies';   Title = 'Applied Policies';        IsArray = $true  }
    @{ Key = 'PolicyMap';         Title = 'Policies (local)';        IsArray = $true  }
    @{ Key = 'GraphPolicyStates'; Title = 'Intune Policies (Graph)'; IsArray = $true  }
    @{ Key = 'Errors';            Title = 'Errors';                  IsArray = $true  }
    @{ Key = 'ImeErrors';         Title = 'IME log errors';          IsArray = $true  }
    @{ Key = 'EventErrors';       Title = 'Event log errors';        IsArray = $true  }
    @{ Key = 'Compliance';        Title = 'Compliance';              IsArray = $true  }
    @{ Key = 'Win32Apps';         Title = 'Win32 Apps';              IsArray = $true  }
    @{ Key = 'Scripts';           Title = 'Scripts';                 IsArray = $true  }
    @{ Key = 'Autopilot';         Title = 'Autopilot / ESP';         IsArray = $true  }
    @{ Key = 'EntraJoin';         Title = 'Entra ID';                IsArray = $false }
    @{ Key = 'Enrollments';       Title = 'Enrollments';             IsArray = $true  }
    @{ Key = 'CoManagement';      Title = 'Co-Management';           IsArray = $false }
    @{ Key = 'Hardware';          Title = 'Hardware';                IsArray = $false }
)
$NameColumns   = 'Setting', 'Check', 'Policy', 'PolicyName', 'AppId', 'PolicyId', 'ProviderID', 'Issue', 'Message', 'Type'
$ValueColumns  = 'Value', 'Result', 'State', 'Code', 'Level', 'Severity', 'Detail', 'EnforcementState'
$SourceColumns = 'Sources', 'Source', 'Provider', 'Log'
$Inv = [Globalization.CultureInfo]::InvariantCulture
$OIC = [StringComparison]::OrdinalIgnoreCase

#region Helpers
function ConvertFrom-JsonText {
    param([string]$Text)
    $cmd = Get-Command ConvertFrom-Json
    if ($cmd.Parameters.ContainsKey('DateKind')) { return ($Text | ConvertFrom-Json -DateKind String) }
    $Text | ConvertFrom-Json
}

function ConvertTo-CellText {
    # Mirrors ReportDocument.Text in src/Shared/ReportDocument.cs
    param($Value)
    if ($null -eq $Value) { return '' }
    if ($Value -is [bool]) { if ($Value) { return 'True' } else { return 'False' } }
    if ($Value -is [datetime]) { return $Value.ToString('yyyy-MM-dd HH:mm:ss', $Inv) }
    if ($Value -is [string]) {
        if ($Value -match '^/Date\((-?\d+)([+-]\d{4})?\)/$') {
            return [DateTimeOffset]::FromUnixTimeMilliseconds([long]$Matches[1]).UtcDateTime.ToString('yyyy-MM-dd HH:mm:ss', $Inv)
        }
        return $Value
    }
    if ($Value -is [ValueType]) { return ([IFormattable]$Value).ToString($null, $Inv) }
    if ($Value -is [Array]) { return (@($Value | ForEach-Object { ConvertTo-CellText $_ }) -join ', ') }
    if ($Value -is [psobject]) {
        $dt = $Value.PSObject.Properties['DateTime']
        if ($dt) { return ConvertTo-CellText $dt.Value }
        return ($Value | ConvertTo-Json -Compress -Depth 5)
    }
    return "$Value"
}

function Get-RowCell {
    param([hashtable]$Row, [string]$Column)
    foreach ($k in $Row.Keys) { if ([string]::Equals($k, $Column, $OIC)) { return $Row[$k] } }
    return ''
}

function Test-RowColumn {
    param([hashtable]$Row, [string]$Column)
    foreach ($k in $Row.Keys) { if ([string]::Equals($k, $Column, $OIC)) { return $true } }
    return $false
}

function Get-FirstColumnValue {
    param([hashtable]$Row, [string[]]$Columns)
    foreach ($c in $Columns) { if (Test-RowColumn $Row $c) { return (Get-RowCell $Row $c) } }
    return ''
}

function Test-TermMatch {
    # Mirrors SearchMatcher.Matches
    param([string]$Term, [bool]$IsExact, [string[]]$Fields)
    foreach ($f in $Fields) {
        if ([string]::IsNullOrEmpty($f)) { continue }
        if ($IsExact) { if ([string]::Equals($f, $Term, $OIC)) { return $true } }
        elseif ($f.IndexOf($Term, $OIC) -ge 0) { return $true }
    }
    return $false
}

function Get-ReportSectionList {
    # Mirrors ReportDocument.Parse: returns sections with rows as ordered hashtables of text.
    param($Root)
    foreach ($info in $SectionList) {
        $prop = $Root.PSObject.Properties[$info.Key]
        if (-not $prop -or $null -eq $prop.Value) { continue }
        $el = $prop.Value
        $rows = [System.Collections.Generic.List[hashtable]]::new()
        $isObject = (-not $info.IsArray) -and ($el -is [psobject]) -and -not ($el -is [Array])
        if ($isObject) {
            foreach ($p in $el.PSObject.Properties) { $rows.Add(@{ Property = $p.Name; Value = (ConvertTo-CellText $p.Value) }) }
        }
        else {
            $items = @($el)
            $firstColumn = 'Value'
            $firstObject = $items | Where-Object { $_ -is [psobject] -and -not ($_ -is [string]) -and -not ($_ -is [ValueType]) } | Select-Object -First 1
            if ($firstObject) { $firstColumn = @($firstObject.PSObject.Properties)[0].Name }
            foreach ($item in $items) {
                $cells = @{}
                if ($item -is [psobject] -and -not ($item -is [string]) -and -not ($item -is [ValueType])) {
                    foreach ($p in $item.PSObject.Properties) { $cells[$p.Name] = ConvertTo-CellText $p.Value }
                }
                else { $cells[$firstColumn] = ConvertTo-CellText $item }
                $rows.Add($cells)
            }
        }
        [pscustomobject]@{ Key = $info.Key; Title = $info.Title; IsObject = $isObject; Rows = $rows }
    }
}

function Get-RowState {
    # Mirrors SettingSearchIndex.StateOf
    param([string]$SectionKey, [hashtable]$Row, [string]$AreaSetting, $Conflicts)
    switch ($SectionKey) {
        'AppliedPolicies' {
            $s = Get-RowCell $Row 'State'
            if ($s.Length -gt 0) { return $s }
            if ($AreaSetting -and $Conflicts.Contains($AreaSetting)) { return 'Conflict' }
            return 'OK'
        }
        'Conflicts' { return 'Conflict' }
        'Errors'    { return 'Error' }
        'ImeErrors' { if ((Get-RowCell $Row 'Level') -ceq 'Warning') { return 'Warning' }; return 'Error' }
        'EventErrors' { if ((Get-RowCell $Row 'Level') -ceq 'Warning') { return 'Warning' }; return 'Error' }
        'Autopilot' { switch -CaseSensitive (Get-RowCell $Row 'State') { 'Error' { return 'Error' } 'Warning' { return 'Warning' } default { return 'OK' } } }
        'Compliance' { $s = Get-RowCell $Row 'State'; if ($s.Length -gt 0) { return $s }; if ((Get-RowCell $Row 'Met') -eq 'False') { return 'Warning' }; return 'OK' }
        'PolicyMap' {
            $n = @{}; foreach ($c in 'Errors', 'Conflicts', 'Missing', 'Different') { $v = 0; [void][int]::TryParse((Get-RowCell $Row $c), [ref]$v); $n[$c] = $v }
            if ($n.Errors -gt 0) { return 'Error' }; if ($n.Conflicts -gt 0) { return 'Conflict' }
            if ($n.Missing -gt 0 -or $n.Different -gt 0) { return 'Warning' }; return 'OK'
        }
        'GraphPolicyStates' {
            switch ((Get-RowCell $Row 'State').ToLowerInvariant()) { 'error' { return 'Error' } 'conflict' { return 'Conflict' } default { return 'OK' } }
        }
        'Win32Apps' { if ((Get-RowCell $Row 'Result') -ceq 'Error') { return 'Error' }; return 'OK' }
        'Scripts'   { if ((Get-RowCell $Row 'Result') -cin 'Failed', 'Error') { return 'Error' }; return 'OK' }
        'Issues' {
            switch -CaseSensitive (Get-RowCell $Row 'Severity') { 'High' { return 'Error' } 'Medium' { return 'Warning' } default { return 'OK' } }
        }
        default { return 'OK' }
    }
}
#endregion

#region Catalog (mirrors SettingCatalog)
$catalog = [System.Collections.Generic.List[object]]::new()
$byPath = @{}
$byName = @{}
if (Test-Path -LiteralPath $CatalogPath) {
    $catRoot = ConvertFrom-JsonText ([IO.File]::ReadAllText((Resolve-Path -LiteralPath $CatalogPath)))
    $catItems = if ($catRoot -is [Array]) { $catRoot } else { $catRoot.settings }
    foreach ($e in @($catItems)) {
        $f = @{}
        foreach ($p in 'id', 'name', 'displayName', 'baseUri', 'offsetUri', 'keywords') {
            $pp = $e.PSObject.Properties[$p]
            $f[$p] = if ($pp) { $pp.Value } else { $null }
        }
        $c = [pscustomobject]@{
            Id = "$($f.id)"; Name = "$($f.name)"; DisplayName = "$($f.displayName)"
            CspPath = "$($f.baseUri)$($f.offsetUri)"; Keywords = @($f.keywords | Where-Object { $_ })
            Scope = ''; Area = ''; Setting = ''; ShortPath = "$($e.name)"
        }
        if ($c.CspPath -match '^\./(Device|User)/Vendor/MSFT/Policy/Config/([^/]+)/([^/]+)$') {
            $c.Scope = $Matches[1].Substring(0, 1).ToUpperInvariant() + $Matches[1].Substring(1).ToLowerInvariant()
            $c.Area = $Matches[2]; $c.Setting = $Matches[3]; $c.ShortPath = "$($c.Area)/$($c.Setting)"
            $key = "$($c.Scope)/$($c.Area)/$($c.Setting)".ToLowerInvariant()
            if (-not $byPath.ContainsKey($key)) { $byPath[$key] = $c }
        }
        if ($c.Name.Length -gt 0) {
            $nk = $c.Name.ToLowerInvariant()
            if (-not $byName.ContainsKey($nk)) { $byName[$nk] = [System.Collections.Generic.List[object]]::new() }
            $byName[$nk].Add($c)
        }
        $catalog.Add($c)
    }
}
else { Write-Verbose "No settings catalog at $CatalogPath - display names only from the report." }

function Find-CatalogSetting {
    param([string]$Scope, [string]$Area, [string]$Setting)
    if (-not $Scope) { $Scope = 'Device' }
    $key = "$Scope/$Area/$Setting".ToLowerInvariant()
    if ($byPath.ContainsKey($key)) { return $byPath[$key] }
    $nk = $Setting.ToLowerInvariant()
    if ($byName.ContainsKey($nk) -and $byName[$nk].Count -eq 1) { return $byName[$nk][0] }
    return $null
}
#endregion

#region Files
$files = foreach ($j in $Json) {
    if (Test-Path -LiteralPath $j -PathType Container) { Get-ChildItem -LiteralPath $j -Filter *.json -File }
    else { Get-ChildItem -Path $j -File }
}
$files = @($files | Sort-Object FullName -Unique)
if (-not $files) { throw "No report JSON found: $($Json -join ', ')" }
$term = $Name.Trim()
if ($term.Length -eq 0) { throw 'Search term is empty.' }
#endregion

$all = foreach ($file in $files) {
    $root = ConvertFrom-JsonText ([IO.File]::ReadAllText($file.FullName))
    $sections = @(Get-ReportSectionList $root)

    $device = $null
    $bl = $root.PSObject.Properties['Baseline']
    if ($bl -and $bl.Value -and $bl.Value.PSObject.Properties['Name']) { $device = ConvertTo-CellText $bl.Value.Name }
    if (-not $device) {
        $hw = $sections | Where-Object Key -eq 'Hardware'
        if ($hw) { $device = ($hw.Rows | Where-Object { $_.Property -ceq 'ComputerName' } | Select-Object -First 1).Value }
    }
    if (-not $device) { $device = $file.BaseName }

    $conflicts = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($s in $sections | Where-Object Key -eq 'Conflicts') {
        foreach ($r in $s.Rows) {
            $a = Get-RowCell $r 'Area'; $st = Get-RowCell $r 'Setting'
            if ($a.Length -gt 0 -and $st.Length -gt 0) { [void]$conflicts.Add("$a/$st") }
        }
    }

    $appliedIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($section in $sections) {
        for ($i = 0; $i -lt $section.Rows.Count; $i++) {
            $row = $section.Rows[$i]
            $area = Get-RowCell $row 'Area'; $set = Get-RowCell $row 'Setting'
            $policyRow = $area.Length -gt 0 -and $set.Length -gt 0
            if ($section.IsObject) { $setting = Get-RowCell $row 'Property'; $value = Get-RowCell $row 'Value' }
            else {
                $setting = if ($policyRow) { "$area/$set" } else { Get-FirstColumnValue $row $NameColumns }
                $value = Get-FirstColumnValue $row $ValueColumns
            }
            $scope = Get-RowCell $row 'Scope'; if ($scope.Length -eq 0) { $scope = 'Device' }
            $cat = $null
            if ($policyRow -and $section.Key -in 'AppliedPolicies', 'Conflicts') { $cat = Find-CatalogSetting $scope $area $set }
            if ($cat -and $section.Key -eq 'AppliedPolicies') { [void]$appliedIds.Add($cat.Id) }

            $displayName = @((Get-RowCell $row 'FriendlyName'), (Get-RowCell $row 'DisplayName'), (Get-RowCell $row 'Name'), $(if ($cat) { $cat.DisplayName } else { '' })) |
                Where-Object { $_ } | Select-Object -First 1
            if (-not $displayName) { $displayName = '' }
            $cspPath = Get-RowCell $row 'CspPath'
            if ($cspPath.Length -eq 0 -and $section.Key -eq 'AppliedPolicies' -and $policyRow) { $cspPath = "./$scope/Vendor/MSFT/Policy/Config/$area/$set" }
            $leaf = if ($setting.Contains('/')) { $setting.Substring($setting.LastIndexOf('/') + 1) } else { $setting }
            $source = Get-FirstColumnValue $row $SourceColumns

            $names = @($setting, $leaf, $displayName, $displayName.Replace(' ', ''), $cspPath)
            $names += @((Get-RowCell $row 'PolicyName') -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
            if ($cat) { $names += $cat.Keywords }
            $hit = (Test-TermMatch $term $Exact.IsPresent $names) -or ($InValues -and (Test-TermMatch $term $Exact.IsPresent @($value, $source, (Get-RowCell $row 'Reason'))))
            if (-not $hit) { continue }

            [pscustomobject]@{
                Device      = $device
                Category    = $section.Title
                SectionKey  = $section.Key
                RowIndex    = $i
                DisplayName = $displayName
                Setting     = $setting
                Value       = $value
                Source      = $source
                PolicyName  = Get-RowCell $row 'PolicyName'
                State       = Get-RowState $section.Key $row $(if ($policyRow) { "$area/$set" } else { $null }) $conflicts
                CspPath     = $cspPath
            }
        }
    }

    if (-not $NoCatalogHints) {
        $n = 0
        foreach ($c in $catalog) {
            if ($n -ge $MaxNotConfigured) { break }
            if ($appliedIds.Contains($c.Id)) { continue }
            $fields = @($c.DisplayName, $c.Name, $c.ShortPath, $c.CspPath) + $c.Keywords
            if (-not (Test-TermMatch $term $Exact.IsPresent $fields)) { continue }
            $n++
            [pscustomobject]@{
                Device = $device; Category = 'Settings Catalog'; SectionKey = ''; RowIndex = -1
                DisplayName = $c.DisplayName; Setting = $c.ShortPath; Value = ''; Source = ''; PolicyName = ''
                State = 'NotConfigured'; CspPath = $c.CspPath
            }
        }
    }
}

if ($AsJson) { ConvertTo-Json -InputObject @($all) -Depth 3 }
else { $all | Select-Object Device, Category, DisplayName, Setting, Value, Source, PolicyName, State }
