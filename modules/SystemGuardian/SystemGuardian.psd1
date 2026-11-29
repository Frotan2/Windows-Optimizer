@{
    RootModule        = 'SystemGuardian.psm1'
    ModuleVersion     = '1.0.0'
    GUID              = '7f6d9a2e-4c31-4a58-9d1b-2e8f0a6c4b71'
    Author            = 'System Guardian'
    CompanyName       = 'System Guardian'
    CopyrightTerms    = 'Copyright (c) System Guardian contributors.'
    Description       = 'Safe, local-only Windows maintenance: safety policy, operation vetting, temp-file cleanup, and system audit. Mirrors the C# safety engine guarantees.'
    PowerShellVersion = '5.1'
    FunctionsToExport = @(
        'Get-GuardianSafetyPolicy',
        'Test-GuardianComponent',
        'Test-GuardianOperation',
        'Test-GuardianProtectedRegistryPath',
        'Test-GuardianProtectedDirectory',
        'Get-GuardianTempFiles',
        'Remove-GuardianTempFiles',
        'Get-GuardianAudit'
    )
    CmdletsToExport   = @()
    VariablesToExport = @()
    AliasesToExport   = @()
}
