$repositoryRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Import-Module (Join-Path $repositoryRoot 'scripts/internal/UzonMail.DockerBuild.psm1') -Force

InModuleScope UzonMail.DockerProxy {
    Describe 'Docker build proxy selection' {
        It 'uses the Docker Desktop host address when Windows port is open' {
            Mock Test-WindowsProxyPort { $true }
            Mock Write-BuildMessage {}
            $arguments = @(Get-DockerProxyBuildArguments -DockerEnvironment ([pscustomobject]@{ UseWsl = $false }))
            ($arguments -contains 'http_proxy=http://host.docker.internal:7890') | Should Be $true
            ($arguments -contains 'HTTPS_PROXY=http://host.docker.internal:7890') | Should Be $true
            ($arguments -contains '--network') | Should Be $false
        }

        It 'clears inherited proxies and bypass rules when no proxy is available' {
            Mock Test-WindowsProxyPort { $false }
            Mock Write-BuildMessage {}
            $arguments = @(Get-DockerProxyBuildArguments -DockerEnvironment ([pscustomobject]@{ UseWsl = $false }))
            foreach ($name in @('HTTP_PROXY', 'http_proxy', 'HTTPS_PROXY', 'https_proxy', 'ALL_PROXY', 'all_proxy', 'FTP_PROXY', 'ftp_proxy', 'NO_PROXY', 'no_proxy')) {
                ($arguments -contains "$name=") | Should Be $true
            }
            ($arguments -contains '--network') | Should Be $false
        }

        It 'uses host networking for a WSL loopback proxy' {
            Mock Get-WslWindowsProxyHost { '127.0.0.1' }
            Mock Write-BuildMessage {}
            $environment = [pscustomobject]@{ UseWsl = $true; Distribution = 'Ubuntu' }
            $arguments = @(Get-DockerProxyBuildArguments -DockerEnvironment $environment)
            $arguments[0] | Should Be '--network'
            $arguments[1] | Should Be 'host'
            ($arguments -contains 'http_proxy=http://127.0.0.1:7890') | Should Be $true
        }

        It 'uses the Windows NAT gateway without host networking' {
            Mock Get-WslWindowsProxyHost { '172.20.0.1' }
            Mock Write-BuildMessage {}
            $environment = [pscustomobject]@{ UseWsl = $true; Distribution = 'Ubuntu' }
            $arguments = @(Get-DockerProxyBuildArguments -DockerEnvironment $environment)
            ($arguments -contains 'http_proxy=http://172.20.0.1:7890') | Should Be $true
            ($arguments -contains '--network') | Should Be $false
        }
    }

    Describe 'WSL proxy discovery' {
        It 'checks loopback before querying network mode' {
            Mock Test-WslProxyPort { $true }
            Mock Invoke-WslBuildCommand { throw 'must not query routes' }
            Get-WslWindowsProxyHost -Distribution Ubuntu | Should Be '127.0.0.1'
            Assert-MockCalled Test-WslProxyPort -Times 1 -Exactly -Scope It -ParameterFilter {
                $ProxyHost -eq '127.0.0.1' -and $Distribution -eq 'Ubuntu'
            }
        }

        It 'does not treat a mirrored network router as Windows' {
            Mock Test-WslProxyPort { $false }
            Mock Invoke-WslBuildCommand { 'mirrored' }
            Get-WslWindowsProxyHost -Distribution Ubuntu | Should BeNullOrEmpty
            Assert-MockCalled Test-WslProxyPort -Times 1 -Exactly -Scope It
        }

        It 'finds and probes the Windows gateway in NAT mode' {
            Mock Test-WslProxyPort { $ProxyHost -eq '172.20.0.1' }
            Mock Invoke-WslBuildCommand {
                if ($BashCommand -match 'wslinfo') { return 'nat' }
                return '172.20.0.1'
            }
            Get-WslWindowsProxyHost -Distribution Ubuntu | Should Be '172.20.0.1'
        }

        It 'uses direct access if neither NAT candidate is reachable' {
            Mock Test-WslProxyPort { $false }
            Mock Invoke-WslBuildCommand {
                if ($BashCommand -match 'wslinfo') { return 'nat' }
                return '172.20.0.1'
            }
            Get-WslWindowsProxyHost -Distribution Ubuntu | Should BeNullOrEmpty
        }

        It 'reports invalid gateway data' {
            Mock Test-WslProxyPort { $false }
            Mock Invoke-WslBuildCommand {
                if ($BashCommand -match 'wslinfo') { return 'nat' }
                return 'invalid gateway'
            }
            { Get-WslWindowsProxyHost -Distribution Ubuntu } | Should Throw '无法解析'
        }
    }

    Describe 'WSL proxy probe results' {
        It 'recognizes an available port and applies a two second deadline' {
            Mock Invoke-WslBuildCommand { 'available' }
            Test-WslProxyPort -ProxyHost '127.0.0.1' -Distribution Ubuntu | Should Be $true
            Assert-MockCalled Invoke-WslBuildCommand -Times 1 -Exactly -Scope It -ParameterFilter {
                $Distribution -eq 'Ubuntu' -and $BashCommand -match 'timeout 2 bash' -and $BashCommand -match '1\|124'
            }
        }

        It 'returns false for a refused or timed out connection' {
            Mock Invoke-WslBuildCommand { 'unavailable' }
            Test-WslProxyPort -ProxyHost '127.0.0.1' -Distribution Ubuntu | Should Be $false
        }

        It 'preserves WSL execution errors' {
            Mock Invoke-WslBuildCommand { throw 'WSL unavailable' }
            { Test-WslProxyPort -ProxyHost '127.0.0.1' -Distribution Ubuntu } | Should Throw 'WSL unavailable'
        }
    }
}

InModuleScope UzonMail.DockerBuild {
    Describe 'Docker build proxy argument delivery' {
        It 'passes proxy arguments to the local Docker CLI' {
            Mock Get-DockerProxyBuildArguments { '--build-arg'; 'http_proxy=http://host.docker.internal:7890' }
            Mock Invoke-BuildNativeCommand {}
            Build-DockerImage -ServiceDirectory $TestDrive -Version '1.2.3.0' -DockerEnvironment ([pscustomobject]@{ UseWsl = $false }) | Out-Null
            Assert-MockCalled Invoke-BuildNativeCommand -Times 1 -Exactly -Scope It -ParameterFilter {
                $Arguments[0] -eq 'build' -and $Arguments -contains 'http_proxy=http://host.docker.internal:7890'
            }
        }

        It 'quotes WSL proxy arguments and cleans the context after installation fails' {
            Mock Get-DockerProxyBuildArguments { '--network'; 'host'; '--build-arg'; 'http_proxy=http://127.0.0.1:7890' }
            Mock ConvertTo-WslPath { '/mnt/d/service' }
            Mock Write-BuildMessage {}
            Mock Invoke-WslBuildCommand {
                if ($BashCommand -match '^mktemp') { return '/tmp/uzonmail-docker-build-test' }
                if ($BashCommand -match '^docker build') { throw 'apt installation failed' }
            }
            $environment = [pscustomobject]@{ UseWsl = $true; Distribution = 'Ubuntu' }
            { Build-DockerImage -ServiceDirectory $TestDrive -Version '1.2.3.0' -DockerEnvironment $environment } | Should Throw 'apt installation failed'
            Assert-MockCalled Invoke-WslBuildCommand -Times 1 -Exactly -Scope It -ParameterFilter {
                $BashCommand -match "^docker build '--network' 'host' '--build-arg' 'http_proxy=http://127.0.0.1:7890'"
            }
            Assert-MockCalled Invoke-WslBuildCommand -Times 1 -Exactly -Scope It -ParameterFilter { $BashCommand -match '^rm -rf' }
            Assert-MockCalled Invoke-WslBuildCommand -Times 0 -Exactly -Scope It -ParameterFilter { $BashCommand -match '^docker tag|^docker push' }
        }
    }
}
