Set-StrictMode -Version Latest

function Wait-DebugHealth {
    <# .SYNOPSIS
    根据本次宿主公布的实际监听地址等待健康，超时或进程退出时失败。
    #>
    param($Process, [string]$OutputPath, [int]$TimeoutSeconds)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $listener = $null
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if ($Process.HasExited) { throw "启动进程提前退出：$($Process.ExitCode)" }
        if ($null -eq $listener) {
            $line = Get-Content -LiteralPath $OutputPath -ReadCount 1 -ErrorAction Stop |
                ForEach-Object { $_.TrimStart() } | Where-Object { $_.StartsWith('[BACKEND_LISTENING] ') } | Select-Object -First 1
            if ($line) { $listener = $line.Substring(20) | ConvertFrom-Json }
        }
        if ($null -ne $listener) {
            foreach ($address in $listener.addresses) {
                $uri = [UriBuilder]::new($address)
                if ($uri.Host -in @('[::]', '::', '0.0.0.0', '*', '+')) { $uri.Host = 'localhost' }
                $uri.Path = '/api/v1/health'
                $remaining = $TimeoutSeconds - $watch.Elapsed.TotalSeconds
                if ($remaining -le 0) { break }
                try {
                    $response = Invoke-WebRequest -Uri $uri.Uri -TimeoutSec ([Math]::Min(3, [Math]::Ceiling($remaining))) -SkipHttpErrorCheck -ErrorAction Stop
                    if ($response.StatusCode -eq 200 -and $response.Content.Trim() -eq 'Healthy' -and -not $Process.HasExited) {
                        return [pscustomobject]@{ ServicePid = $listener.processId; HealthUrl = $uri.Uri.AbsoluteUri }
                    }
                }
                catch [System.Net.Http.HttpRequestException] { }
                catch [System.Threading.Tasks.TaskCanceledException] { }
            }
        }
        Start-Sleep -Milliseconds 1000
    }
    throw "后端健康检查超时（$TimeoutSeconds 秒）。"
}

function Start-DebugRuntime {
    <# .SYNOPSIS
    独立启动 Server 配置，健康后返回 PID 与日志；失败仅清理本次进程树。
    #>
    param([string]$RepositoryRoot, [string]$ProjectPath, [int]$StartupTimeoutSeconds)
    $logRoot = Join-Path $RepositoryRoot ('build/debug-backend/' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $logRoot -Force | Out-Null
    $stdout = Join-Path $logRoot 'stdout.log'
    $stderr = Join-Path $logRoot 'stderr.log'
    $arguments = 'run --project "' + $ProjectPath + '" --configuration Debug --no-build --no-restore --launch-profile Server'
    $process = $null
    $ready = $false
    try {
        Write-Host "[BACKEND_STARTING] 日志：$logRoot"
        $process = Start-Process dotnet -ArgumentList $arguments -WorkingDirectory $RepositoryRoot -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        $health = Wait-DebugHealth -Process $process -OutputPath $stdout -TimeoutSeconds $StartupTimeoutSeconds
        $ready = $true
        $result = [pscustomobject]@{ LauncherPid = $process.Id; ServicePid = $health.ServicePid; HealthUrl = $health.HealthUrl; StdoutLog = $stdout; StderrLog = $stderr }
        Write-Host ('[BACKEND_READY] ' + ($result | ConvertTo-Json -Compress))
        return $result
    }
    catch { throw [InvalidOperationException]::new("后端启动失败，日志：$logRoot。$($_.Exception.Message)", $_.Exception) }
    finally {
        if ($null -ne $process) {
            try {
                if (-not $ready -and -not $process.HasExited) {
                    $process.Kill($true)
                    $process.WaitForExit(30000) | Out-Null
                }
            }
            finally { $process.Dispose() }
        }
    }
}

Export-ModuleMember -Function Start-DebugRuntime
