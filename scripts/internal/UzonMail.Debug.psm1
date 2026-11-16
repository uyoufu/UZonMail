Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'UzonMail.Debug.Runtime.psm1') -Force

function Get-DebugProjects {
    <# .SYNOPSIS
    按插件、数据库、宿主顺序返回需要显式编译的项目，排除生成目录。
    #>
    param([string]$ApiRoot)
    $plugins = @(Get-ChildItem -LiteralPath (Join-Path $ApiRoot 'Plugins') -Recurse -File -Filter '*.csproj' |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|\.git)[\\/]' } | Sort-Object FullName)
    if ($plugins.Count -eq 0) { throw '未发现插件项目。' }
    $paths = @($plugins.FullName) + @(
        (Join-Path $ApiRoot 'UZonMailDB/UzonMailDB.csproj'),
        (Join-Path $ApiRoot 'UZonMailService/UzonMailService.csproj')
    )
    foreach ($path in $paths) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "项目不存在：$path" }
    }
    return $paths
}

function Test-DebugServiceProcess {
    <# .SYNOPSIS
    仅接受当前仓库输出目录中的宿主 EXE 或以绝对路径运行的宿主 DLL。
    #>
    param($ProcessInfo, [string]$ServiceRoot)
    $binRoot = [IO.Path]::GetFullPath((Join-Path $ServiceRoot 'bin')) + [IO.Path]::DirectorySeparatorChar
    $exe = [string]$ProcessInfo.ExecutablePath
    if ($ProcessInfo.Name -ieq 'UzonMailService.exe') {
        return $exe.StartsWith($binRoot, [StringComparison]::OrdinalIgnoreCase)
    }
    if ($ProcessInfo.Name -ine 'dotnet.exe') { return $false }
    $command = [string]$ProcessInfo.CommandLine
    $pattern = '(?i)(?:^|\s)"?' + [regex]::Escape($binRoot) + '[^"\r\n]*?\\UzonMailService\.dll"?(?=\s|$)'
    return $command -match $pattern
}

function Get-DebugProcessSnapshot {
    # 启动与停止共用同一候选进程集合，再通过 Test-DebugServiceProcess 校验仓库归属。
    if (-not $IsWindows) { throw '后端调试脚本仅支持 Windows。' }
    Get-CimInstance Win32_Process -Filter "Name = 'UzonMailService.exe' OR Name = 'dotnet.exe'" -ErrorAction Stop
}

function Stop-DebugBackend {
    <# .SYNOPSIS
    关闭已确认属于本仓库的服务，以及直接托管它的 dotnet run 进程。
    #>
    param([string]$ServiceRoot)
    $processes = @(Get-DebugProcessSnapshot)
    $targets = @($processes | Where-Object { Test-DebugServiceProcess $_ $ServiceRoot })
    $ids = [Collections.Generic.HashSet[int]]::new()
    foreach ($target in $targets) {
        [void]$ids.Add([int]$target.ProcessId)
        $parent = $processes | Where-Object { $_.ProcessId -eq $target.ParentProcessId } | Select-Object -First 1
        if ($parent -and $parent.Name -ieq 'dotnet.exe' -and $parent.CommandLine -match '(?i)\brun\b') {
            [void]$ids.Add([int]$parent.ProcessId)
        }
    }
    foreach ($processId in $ids) {
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if ($null -eq $process) { continue }
        Write-Host "停止后端进程 PID=$processId"
        try {
            $process.Kill($true)
            if (-not $process.WaitForExit(30000)) { throw "后端进程 $processId 未在 30 秒内退出。" }
        }
        finally { $process.Dispose() }
    }
}

function Invoke-DebugBuild {
    <# .SYNOPSIS
    编译单个项目，实时继承终端输出；失败、取消或十分钟超时均停止构建进程树。
    #>
    param([string]$ProjectPath)
    Write-Host "编译：$ProjectPath" -ForegroundColor Cyan
    $info = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $info.UseShellExecute = $false
    foreach ($argument in @('build', $ProjectPath, '--configuration', 'Debug', '--nologo')) {
        $info.ArgumentList.Add($argument)
    }
    $process = [Diagnostics.Process]::Start($info)
    try {
        $deadline = [DateTime]::UtcNow.AddMinutes(10)
        while (-not $process.WaitForExit(250)) {
            if ([DateTime]::UtcNow -ge $deadline) { throw "编译超时（10 分钟）：$ProjectPath" }
        }
        if ($process.ExitCode -ne 0) { throw "编译失败（退出码 $($process.ExitCode)）：$ProjectPath" }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit(30000) | Out-Null }
        $process.Dispose()
    }
}

function Assert-DebugEnvironment {
    # dotnet run --no-build 仍通过 SDK 解析项目和启动配置。
    if (-not $IsWindows) { throw '后端调试脚本仅支持 Windows。' }
    Get-Command dotnet -ErrorAction Stop | Out-Null
    $sdkVersions = & dotnet --list-sdks
    if ($LASTEXITCODE -ne 0 -or -not ($sdkVersions -match '^10\.')) { throw '需要安装 .NET 10 SDK。' }
}

function Start-DebugBackend {
    <# .SYNOPSIS
    复用本仓库已有实例，或使用现有 Debug 产物启动 Server 配置并等待健康；不编译。
    #>
    param([Parameter(Mandatory)][string]$RepositoryRoot, [ValidateRange(1, 3600)][int]$StartupTimeoutSeconds = 120)
    $serviceRoot = Join-Path $RepositoryRoot 'src/api/UZonMailService'
    $existing = @(Get-DebugProcessSnapshot | Where-Object { Test-DebugServiceProcess $_ $serviceRoot })
    if ($existing.Count -gt 0) {
        Write-Host "后端已运行，复用 PID=$($existing.ProcessId -join ', ')（未重新检查健康）。"
        return
    }
    Assert-DebugEnvironment
    $projectPath = Join-Path $serviceRoot 'UzonMailService.csproj'
    try {
        Start-DebugRuntime -RepositoryRoot $RepositoryRoot -ProjectPath $projectPath -StartupTimeoutSeconds $StartupTimeoutSeconds
    }
    catch {
        throw [InvalidOperationException]::new("$($_.Exception.Message) 若缺少编译产物，请执行 debug-backend.ps1 refresh。", $_.Exception)
    }
}

function Refresh-DebugBackend {
    <# .SYNOPSIS
    验证环境、停止旧实例并完成 Debug 编译，使用 Server 配置后台运行宿主并等待健康。
    #>
    param([Parameter(Mandatory)][string]$RepositoryRoot, [ValidateRange(1, 3600)][int]$StartupTimeoutSeconds = 120)
    Assert-DebugEnvironment
    $apiRoot = Join-Path $RepositoryRoot 'src/api'
    $projects = @(Get-DebugProjects $apiRoot)
    $serviceRoot = Join-Path $apiRoot 'UZonMailService'
    Push-Location -LiteralPath $RepositoryRoot
    try {
        Stop-DebugBackend $serviceRoot
        foreach ($project in $projects) { Invoke-DebugBuild $project }
        Start-DebugRuntime -RepositoryRoot $RepositoryRoot -ProjectPath $projects[-1] -StartupTimeoutSeconds $StartupTimeoutSeconds
    }
    finally { Pop-Location }
}

Export-ModuleMember -Function Start-DebugBackend, Stop-DebugBackend, Refresh-DebugBackend, Get-DebugProjects, Test-DebugServiceProcess
