@{
    Severity     = @('Error', 'Warning')
    ExcludeRules = @(
        # Console tools: coloured output via Write-Host is intended.
        'PSAvoidUsingWriteHost',
        # Internal helper functions; -WhatIf/-Confirm would add no value here.
        'PSUseShouldProcessForStateChangingFunctions',
        # Report sections are collected in script-scope variables and read later.
        'PSUseDeclaredVarsMoreThanAssignments'
    )
}
