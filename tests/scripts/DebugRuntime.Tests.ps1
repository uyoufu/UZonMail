Import-Module (Join-Path $PSScriptRoot '../../scripts/internal/UzonMail.Debug.Runtime.psm1') -Force

Describe 'Backend readiness polling' {
    InModuleScope UzonMail.Debug.Runtime {
        It 'uses the runtime port and normalizes wildcard listening addresses' {
            Mock Get-Content { ' [BACKEND_LISTENING] {"processId":42,"addresses":["http://[::]:23456"]}'; 1..150 | ForEach-Object { 'later log message' } }
            Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200; Content = 'Healthy' } }
            $process = [pscustomobject]@{ HasExited = $false }
            $result = Wait-DebugHealth $process 'unused.log' 2
            $result.HealthUrl | Should Be 'http://localhost:23456/api/v1/health'
            $result.ServicePid | Should Be 42
        }

        It 'fails immediately when the launcher exits' {
            $process = [pscustomobject]@{ HasExited = $true; ExitCode = 1 }
            $failure = $null
            try { Wait-DebugHealth $process 'unused.log' 1 } catch { $failure = $_ }
            $failure | Should Not BeNullOrEmpty
        }

        It 'does not accept a non-health response as ready' {
            Mock Get-Content { '[BACKEND_LISTENING] {"processId":42,"addresses":["http://localhost:23456"]}' }
            Mock Invoke-WebRequest { [pscustomobject]@{ StatusCode = 200; Content = '<html>Healthy</html>' } }
            $failure = $null
            try { Wait-DebugHealth ([pscustomobject]@{ HasExited = $false }) 'unused.log' 1 } catch { $failure = $_ }
            $failure | Should Not BeNullOrEmpty
        }

        It 'waits for initialization after the listener starts' {
            Mock Get-Content { '[BACKEND_LISTENING] {"processId":42,"addresses":["http://localhost:23456"]}' }
            $script:attempt = 0
            Mock Invoke-WebRequest {
                $script:attempt++
                if ($script:attempt -eq 1) { return [pscustomobject]@{ StatusCode = 503; Content = 'Unhealthy' } }
                [pscustomobject]@{ StatusCode = 200; Content = 'Healthy' }
            }
            $result = Wait-DebugHealth ([pscustomobject]@{ HasExited = $false }) 'unused.log' 3
            $result.ServicePid | Should Be 42
            Assert-MockCalled Invoke-WebRequest -Times 2 -Exactly -Scope It
        }
    }
}
