$repositoryRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$entryPath = Join-Path $repositoryRoot 'scripts/debug-backend.ps1'
Import-Module (Join-Path $repositoryRoot 'scripts/internal/UzonMail.Debug.psm1') -Force

Describe 'Backend debug command dispatch' {
    BeforeEach {
        Mock Import-Module {}
        Mock Start-DebugBackend {}
        Mock Stop-DebugBackend {}
        Mock Refresh-DebugBackend {}
    }

    It 'defaults to start' {
        & $entryPath
        Assert-MockCalled Start-DebugBackend -Times 1 -Exactly -Scope It -ParameterFilter { $StartupTimeoutSeconds -eq 120 }
        Assert-MockCalled Stop-DebugBackend -Times 0 -Exactly -Scope It
        Assert-MockCalled Refresh-DebugBackend -Times 0 -Exactly -Scope It
    }

    It 'dispatches explicit start and its timeout' {
        & $entryPath start -StartupTimeoutSeconds 37
        Assert-MockCalled Start-DebugBackend -Times 1 -Exactly -Scope It -ParameterFilter { $StartupTimeoutSeconds -eq 37 }
    }

    It 'dispatches stop without starting or refreshing' {
        & $entryPath stop
        Assert-MockCalled Stop-DebugBackend -Times 1 -Exactly -Scope It -ParameterFilter { $ServiceRoot -eq (Join-Path $repositoryRoot 'src/api/UZonMailService') }
        Assert-MockCalled Start-DebugBackend -Times 0 -Exactly -Scope It
        Assert-MockCalled Refresh-DebugBackend -Times 0 -Exactly -Scope It
    }

    It 'dispatches refresh and its timeout' {
        & $entryPath refresh -StartupTimeoutSeconds 38
        Assert-MockCalled Refresh-DebugBackend -Times 1 -Exactly -Scope It -ParameterFilter { $StartupTimeoutSeconds -eq 38 }
        Assert-MockCalled Start-DebugBackend -Times 0 -Exactly -Scope It
    }

    It 'rejects unsupported actions before dispatch' {
        & pwsh -NoProfile -File $entryPath invalid 2>$null
        $LASTEXITCODE | Should Not Be 0
        Assert-MockCalled Start-DebugBackend -Times 0 -Exactly -Scope It
        Assert-MockCalled Stop-DebugBackend -Times 0 -Exactly -Scope It
        Assert-MockCalled Refresh-DebugBackend -Times 0 -Exactly -Scope It
    }

    It 'rejects out-of-range timeouts' {
        & pwsh -NoProfile -File $entryPath refresh -StartupTimeoutSeconds 0 2>$null
        $LASTEXITCODE | Should Not Be 0
        & pwsh -NoProfile -File $entryPath start -StartupTimeoutSeconds 3601 2>$null
        $LASTEXITCODE | Should Not Be 0
    }
}
