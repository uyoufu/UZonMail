#requires -Version 7.0
<#
.SYNOPSIS
启动、停止或刷新当前仓库的后端调试服务。
.DESCRIPTION
需要 Windows 和 PowerShell 7；start / refresh 还需要 .NET 10 SDK。
start（默认）仅启动已有产物，已运行时复用；stop 停止服务；refresh 停止、编译后启动。
从任意目录调用均可；新启动的服务健康后返回并保留服务。
.EXAMPLE
./debug-backend.ps1 refresh -StartupTimeoutSeconds 180
.EXAMPLE
./debug-backend.ps1 stop
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)][ValidateSet('start', 'stop', 'refresh')][string]$Action = 'start',
    [ValidateRange(1, 3600)][int]$StartupTimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'internal/UzonMail.Debug.psm1') -Force

try {
    $repositoryRoot = Split-Path $PSScriptRoot -Parent
    switch ($Action) {
        'start' { Start-DebugBackend -RepositoryRoot $repositoryRoot -StartupTimeoutSeconds $StartupTimeoutSeconds }
        'stop' { Stop-DebugBackend -ServiceRoot (Join-Path $repositoryRoot 'src/api/UZonMailService') }
        'refresh' { Refresh-DebugBackend -RepositoryRoot $repositoryRoot -StartupTimeoutSeconds $StartupTimeoutSeconds }
    }
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
