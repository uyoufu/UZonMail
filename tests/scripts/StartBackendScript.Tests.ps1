$repositoryRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Import-Module (Join-Path $repositoryRoot 'scripts/internal/UzonMail.Debug.psm1') -Force

Describe 'Backend debug startup' {
    It 'builds all plugins before the database and service' {
        $projects = @(Get-DebugProjects (Join-Path $repositoryRoot 'src/api'))
        $projects.Count | Should BeGreaterThan 2
        $projects[-2] | Should Match 'UZonMailDB[\\/]UzonMailDB.csproj$'
        $projects[-1] | Should Match 'UZonMailService[\\/]UzonMailService.csproj$'
        $projects[0] | Should Match '[\\/]Plugins[\\/]'
    }

    It 'matches only this repository output including spaces' {
        $root = 'D:\repo with spaces\src\api\UZonMailService'
        $processInfo = [pscustomobject]@{
            Name = 'UzonMailService.exe'; ExecutablePath = "$root\bin\Debug\net10.0\UzonMailService.exe"
            CommandLine = ''
        }
        Test-DebugServiceProcess $processInfo $root | Should Be $true
        Test-DebugServiceProcess $processInfo 'D:\another\UZonMailService' | Should Be $false
        $processInfo.Name = 'dotnet.exe'
        $processInfo.CommandLine = 'dotnet "' + $root + '\bin\Debug\net10.0\UzonMailService.dll"'
        Test-DebugServiceProcess $processInfo $root | Should Be $true
        $processInfo.CommandLine = 'dotnet unrelated.dll'
        Test-DebugServiceProcess $processInfo $root | Should Be $false
    }

    InModuleScope UzonMail.Debug {
        It 'does not build when stopping the old backend fails' {
            Mock Get-DebugProjects { @('plugin.csproj', 'database.csproj', 'service.csproj') }
            Mock Stop-DebugBackend { throw 'cannot stop backend' }
            Mock Invoke-DebugBuild {}
            $failure = $null
            try { Start-DebugBackend $TestDrive } catch { $failure = $_ }
            $failure | Should Not BeNullOrEmpty
            Assert-MockCalled Invoke-DebugBuild -Times 0 -Exactly
        }

        It 'does not start or build later projects after a build failure' {
            Mock Get-DebugProjects { @('plugin.csproj', 'database.csproj', 'service.csproj') }
            Mock Stop-DebugBackend {}
            Mock Invoke-DebugBuild { throw 'build failed' }
            $failure = $null
            try { Start-DebugBackend $TestDrive } catch { $failure = $_ }
            $failure | Should Not BeNullOrEmpty
            Assert-MockCalled Invoke-DebugBuild -Times 1 -Exactly
        }
    }
}
