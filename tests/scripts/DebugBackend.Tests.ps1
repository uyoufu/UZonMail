$repositoryRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Import-Module (Join-Path $repositoryRoot 'scripts/internal/UzonMail.Debug.psm1') -Force

Describe 'Backend debug lifecycle' {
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
            Mock Assert-DebugEnvironment {}
            Mock Get-DebugProjects { @('plugin.csproj', 'database.csproj', 'service.csproj') }
            Mock Stop-DebugBackend { throw 'cannot stop backend' }
            Mock Invoke-DebugBuild {}
            $failure = $null
            try { Refresh-DebugBackend $TestDrive } catch { $failure = $_ }
            $failure | Should Not BeNullOrEmpty
            Assert-MockCalled Invoke-DebugBuild -Times 0 -Exactly -Scope It
        }

        It 'does not start or build later projects after a build failure' {
            Mock Assert-DebugEnvironment {}
            Mock Get-DebugProjects { @('plugin.csproj', 'database.csproj', 'service.csproj') }
            Mock Stop-DebugBackend {}
            Mock Invoke-DebugBuild { throw 'build failed' }
            Mock Start-DebugRuntime {}
            $failure = $null
            try { Refresh-DebugBackend $TestDrive } catch { $failure = $_ }
            $failure | Should Not BeNullOrEmpty
            Assert-MockCalled Invoke-DebugBuild -Times 1 -Exactly -Scope It
            Assert-MockCalled Start-DebugRuntime -Times 0 -Exactly -Scope It
        }

        It 'refreshes in stop-build-start order even without a running instance' {
            Mock Assert-DebugEnvironment {}
            Mock Get-DebugProjects { @('plugin.csproj', 'database.csproj', 'service.csproj') }
            Mock Get-DebugProcessSnapshot { @() }
            Mock Stop-DebugBackend {}
            Mock Get-Process { throw 'must not stop an unrelated process' }
            $script:events = [Collections.Generic.List[string]]::new()
            Mock Invoke-DebugBuild { $script:events.Add($ProjectPath) }
            Mock Start-DebugRuntime { $script:events.Add('start') }
            Refresh-DebugBackend $TestDrive -StartupTimeoutSeconds 42
            ($script:events -join ',') | Should Be 'plugin.csproj,database.csproj,service.csproj,start'
            Assert-MockCalled Stop-DebugBackend -Times 1 -Exactly -Scope It
            Assert-MockCalled Start-DebugRuntime -Times 1 -Exactly -Scope It -ParameterFilter { $StartupTimeoutSeconds -eq 42 }
        }

        It 'stops before building when refreshing a running service' {
            Mock Assert-DebugEnvironment {}
            Mock Get-DebugProjects { @('plugin.csproj', 'database.csproj', 'service.csproj') }
            $script:events = [Collections.Generic.List[string]]::new()
            Mock Stop-DebugBackend { $script:events.Add('stop') }
            Mock Invoke-DebugBuild { $script:events.Add($ProjectPath) }
            Mock Start-DebugRuntime { $script:events.Add('start') }
            Refresh-DebugBackend $TestDrive
            ($script:events -join ',') | Should Be 'stop,plugin.csproj,database.csproj,service.csproj,start'
        }

        It 'starts existing output without building or stopping' {
            Mock Assert-DebugEnvironment {}
            Mock Get-DebugProcessSnapshot { @() }
            Mock Get-DebugProjects { throw 'must not discover build projects' }
            Mock Invoke-DebugBuild { throw 'must not build' }
            Mock Stop-DebugBackend { throw 'must not stop' }
            Mock Start-DebugRuntime {}
            Start-DebugBackend $TestDrive -StartupTimeoutSeconds 43
            Assert-MockCalled Start-DebugRuntime -Times 1 -Exactly -Scope It -ParameterFilter { $StartupTimeoutSeconds -eq 43 }
        }

        It 'reuses a running service without starting another one' {
            Mock Get-DebugProcessSnapshot {
                [pscustomobject]@{ Name = 'UzonMailService.exe'; ExecutablePath = "$TestDrive\src\api\UZonMailService\bin\Debug\net10.0\UzonMailService.exe"; ProcessId = 42 }
            }
            Mock Start-DebugRuntime { throw 'must not start' }
            Mock Assert-DebugEnvironment { throw 'must not require SDK for reuse' }
            Start-DebugBackend $TestDrive
            Assert-MockCalled Start-DebugRuntime -Times 0 -Exactly -Scope It
        }

        It 'recommends refresh and preserves the cause on missing output' {
            Mock Assert-DebugEnvironment {}
            Mock Get-DebugProcessSnapshot { @() }
            Mock Start-DebugRuntime { throw 'missing executable' }
            $failure = $null
            try { Start-DebugBackend $TestDrive } catch { $failure = $_ }
            $failure.Exception.Message | Should Match 'debug-backend.ps1 refresh'
            $failure.Exception.InnerException.Message | Should Be 'missing executable'
        }

    }
}

Describe 'Backend stop' {
    InModuleScope UzonMail.Debug {
        It 'stops successfully without an instance or SDK' {
            Mock Get-DebugProcessSnapshot { @() }
            Mock Assert-DebugEnvironment { throw 'must not require SDK' }
            Mock Get-Process { throw 'must not stop an unrelated process' }
            Stop-DebugBackend "$TestDrive\src\api\UZonMailService"
            Assert-MockCalled Get-Process -Times 0 -Exactly -Scope It
        }

        It 'stops only the repository service and its direct dotnet run parent' {
            $script:serviceRoot = "$TestDrive\src\api\UZonMailService"
            Mock Get-DebugProcessSnapshot {
                [pscustomobject]@{ Name = 'UzonMailService.exe'; ExecutablePath = "$script:serviceRoot\bin\Debug\net10.0\UzonMailService.exe"; ProcessId = 101; ParentProcessId = 102 }
                [pscustomobject]@{ Name = 'dotnet.exe'; ExecutablePath = 'C:\dotnet\dotnet.exe'; CommandLine = 'dotnet run'; ProcessId = 102; ParentProcessId = 1 }
                [pscustomobject]@{ Name = 'UzonMailService.exe'; ExecutablePath = 'D:\other\bin\UzonMailService.exe'; ProcessId = 103; ParentProcessId = 1 }
            }
            $script:killed = [Collections.Generic.List[int]]::new()
            $script:disposed = [Collections.Generic.List[int]]::new()
            Mock Get-Process {
                $fake = [pscustomobject]@{ Id = [int]$Id[0] }
                $fake | Add-Member ScriptMethod Kill { param($tree) $script:killed.Add($this.Id) }
                $fake | Add-Member ScriptMethod WaitForExit { param($timeout) return $true }
                $fake | Add-Member ScriptMethod Dispose { $script:disposed.Add($this.Id) }
                return $fake
            }
            Stop-DebugBackend $script:serviceRoot
            ($script:killed | Sort-Object) -join ',' | Should Be '101,102'
            ($script:disposed | Sort-Object) -join ',' | Should Be '101,102'
            Assert-MockCalled Get-Process -Times 0 -Exactly -Scope It -ParameterFilter { $Id -eq 103 }
        }
    }
}
