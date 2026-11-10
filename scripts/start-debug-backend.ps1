#requires -Version 7.0
<#
.SYNOPSIS
停止当前仓库的后端，依次编译插件、数据库及宿主，后台启动调试服务并等待健康。
.DESCRIPTION
需要 Windows 和 .NET 10 SDK。从任意目录调用均可；就绪后返回并保留服务。
#>
[CmdletBinding()]
param([ValidateRange(1, 3600)][int]$StartupTimeoutSeconds = 120)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'internal/UzonMail.Debug.psm1') -Force

try {
    $repositoryRoot = Split-Path $PSScriptRoot -Parent
    Start-DebugBackend -RepositoryRoot $repositoryRoot -StartupTimeoutSeconds $StartupTimeoutSeconds
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
