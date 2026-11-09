#requires -Version 7.0
<#
.SYNOPSIS
停止当前仓库的后端，依次编译插件、数据库及宿主，然后前台启动调试服务。
.DESCRIPTION
需要 Windows 和 .NET 10 SDK。从任意目录调用均可；Ctrl+C 结束服务。
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'internal/UzonMail.Debug.psm1') -Force

try {
    $repositoryRoot = Split-Path $PSScriptRoot -Parent
    Start-DebugBackend -RepositoryRoot $repositoryRoot
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
