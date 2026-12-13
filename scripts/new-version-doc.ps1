<#
.SYNOPSIS
生成版本更新内容并发布文档分支
#>
[CmdletBinding()]
param(
    [string]$Version,

    [string]$TargetBranch = 'docs',

    [ValidateSet('Codex', 'OpenCode')]
    [string]$ReleaseNotesProvider = 'Codex',

    [ValidateRange(1, 3600)]
    [int]$ReleaseNotesTimeoutSeconds = 600
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::InputEncoding = [System.Text.Encoding]::UTF8

function Assert-CommandExists {
    param(
        [Parameter(Mandatory = $true)]
        [string]$CommandName
    )

    if (-not (Get-Command $CommandName -ErrorAction SilentlyContinue)) {
        throw "未检测到 $CommandName，请先安装后再执行"
    }
}

function Assert-GitSuccess {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Step
    )

    if ($LASTEXITCODE -ne 0) {
        throw "$Step 失败，已中止"
    }
}

function Get-NormalizedVersion {
    param(
        [Parameter(Mandatory = $true)]
        [string]$InputVersion
    )

    $versionMatch = [regex]::Match($InputVersion.Trim(), '^v?(\d+\.\d+\.\d+)$')
    if (-not $versionMatch.Success) {
        throw '版本号格式不正确，请输入 x.y.z，例如 0.22.1'
    }

    return $versionMatch.Groups[1].Value
}

function Get-DesktopDocumentVersion {
    <#
    .SYNOPSIS
    从桌面项目文件读取用于发布文档的三段版本号
    #>
    param(
        [Parameter(Mandatory = $true)]
        [string]$ProjectPath
    )

    if (-not (Test-Path -LiteralPath $ProjectPath -PathType Leaf)) {
        throw "桌面项目文件不存在：$ProjectPath"
    }

    try {
        [xml]$project = Get-Content -LiteralPath $ProjectPath -Raw -Encoding utf8
    }
    catch {
        throw "无法解析桌面项目文件 $ProjectPath：$($_.Exception.Message)"
    }

    $fileVersionNode = $project.SelectSingleNode('/Project/PropertyGroup/FileVersion')
    if ($null -eq $fileVersionNode -or [string]::IsNullOrWhiteSpace($fileVersionNode.InnerText)) {
        throw "桌面项目文件未配置 FileVersion：$ProjectPath"
    }

    $versionMatch = [regex]::Match($fileVersionNode.InnerText.Trim(), '^(\d+\.\d+\.\d+)\.\d+$')
    if (-not $versionMatch.Success) {
        throw "桌面项目 FileVersion 必须为 x.y.z.build 格式：$($fileVersionNode.InnerText.Trim())"
    }

    return $versionMatch.Groups[1].Value
}

function Get-PreviousVersionTag {
    <#
    .SYNOPSIS
    获取当前提交历史中唯一最近的三段式版本标签
    #>
    $candidateTags = @(& git tag --merged HEAD --list 'v*')
    Assert-GitSuccess -Step '获取当前提交可达的版本标签'

    $versionTagPattern = '^v\d+\.\d+\.\d+$'
    $versionTags = @($candidateTags | Where-Object { $_ -match $versionTagPattern })
    if ($versionTags.Count -eq 0) {
        throw '当前提交历史中未找到 vX.Y.Z 格式的版本标签，无法生成发布说明'
    }

    $tagDistances = foreach ($versionTag in $versionTags) {
        $commitDistanceText = (& git rev-list --count "$versionTag..HEAD" | Out-String).Trim()
        Assert-GitSuccess -Step "计算版本标签 $versionTag 到当前提交的距离"

        $commitDistance = 0
        if (-not [int]::TryParse($commitDistanceText, [ref]$commitDistance)) {
            throw "无法解析版本标签 $versionTag 到当前提交的距离：$commitDistanceText"
        }

        [pscustomobject]@{
            Tag      = $versionTag
            Distance = $commitDistance
        }
    }

    # 标签创建时间无法反映分支拓扑，必须按提交距离选择真正的上一发布点
    $nearestDistance = ($tagDistances | Measure-Object -Property Distance -Minimum).Minimum
    $nearestTags = @($tagDistances | Where-Object { $_.Distance -eq $nearestDistance })
    if ($nearestTags.Count -ne 1) {
        $tagNames = $nearestTags.Tag -join '、'
        throw "找到多个距离当前提交相同的版本标签：$tagNames，无法确定上一个版本"
    }

    return $nearestTags[0].Tag
}

function Get-ReleaseGitLog {
    <#
    .SYNOPSIS
    获取上一个版本标签到当前提交之间的发布候选提交记录
    #>
    param(
        [Parameter(Mandatory = $true)]
        [string]$PreviousVersionTag
    )

    $gitLogEntries = @(& git log --no-merges --format='%H%x1f%s%x1f%b%x1e' "$PreviousVersionTag..HEAD")
    Assert-GitSuccess -Step "获取 $PreviousVersionTag 到当前提交之间的 Git 记录"

    $gitLog = ($gitLogEntries -join [Environment]::NewLine).Trim()
    if ([string]::IsNullOrWhiteSpace($gitLog)) {
        throw "版本标签 $PreviousVersionTag 之后没有提交，无法生成发布说明"
    }

    return $gitLog
}

Assert-CommandExists -CommandName 'git'
Import-Module (Join-Path $PSScriptRoot 'internal/UzonMail.ReleaseNotes.psm1')
Assert-ReleaseNotesProvider -Provider $ReleaseNotesProvider

$repositoryRoot = & git rev-parse --show-toplevel
Assert-GitSuccess -Step '获取仓库根目录'

Push-Location -Path $repositoryRoot
try {
    $currentBranch = & git branch --show-current
    Assert-GitSuccess -Step '获取当前分支'

    if ($currentBranch -ne 'master') {
        Write-Host '切换到 master 分支...' -ForegroundColor Yellow
        & git switch master
        Assert-GitSuccess -Step '切换到 master 分支'
    }

    Write-Host '拉取 master 最新更新...' -ForegroundColor Yellow
    & git pull --ff-only origin master
    Assert-GitSuccess -Step '拉取 master 最新更新'

    $docsDirty = & git status --porcelain -- docs
    Assert-GitSuccess -Step '检查 docs 目录状态'
    if ($docsDirty) {
        throw 'docs 目录已有未提交变更，请先处理后再运行此脚本'
    }

    if ([string]::IsNullOrWhiteSpace($Version)) {
        $desktopProjectPath = Join-Path -Path $repositoryRoot -ChildPath 'src/win-desktop/UzonMailDesktop/UzonMailDesktop.csproj'
        $defaultVersion = Get-DesktopDocumentVersion -ProjectPath $desktopProjectPath
        $versionInput = Read-Host "请输入本次版本号（x.y.z，可带 v 前缀，直接回车使用 $defaultVersion）"
        if ([string]::IsNullOrWhiteSpace($versionInput)) {
            $version = $defaultVersion
            Write-Host "使用桌面项目默认版本号: $version" -ForegroundColor Green
        }
        else {
            $version = Get-NormalizedVersion -InputVersion $versionInput
        }
    }
    else {
        $version = Get-NormalizedVersion -InputVersion $Version
        Write-Host "使用外部传入版本号: $version" -ForegroundColor Green
    }

    $previousVersionTag = Get-PreviousVersionTag
    $releaseGitLog = Get-ReleaseGitLog -PreviousVersionTag $previousVersionTag

    $releaseNotes = Invoke-ReleaseNotesGeneration -Provider $ReleaseNotesProvider `
        -RepositoryRoot $repositoryRoot -Version $version -PreviousVersionTag $previousVersionTag `
        -GitLog $releaseGitLog -TimeoutSeconds $ReleaseNotesTimeoutSeconds

    $updateScriptPath = Join-Path -Path $repositoryRoot -ChildPath 'scripts/internal/update-version-doc.ps1'
    Write-Host '更新中文版本文档...' -ForegroundColor Yellow
    & $updateScriptPath -Version $version -UpdatePath 'docs/docs/downloads.md' -MarkdownContent $releaseNotes.zhMarkdown

    Write-Host '更新英文版本文档...' -ForegroundColor Yellow
    & $updateScriptPath -Version $version -UpdatePath 'docs/docs/en/downloads.md' -MarkdownContent $releaseNotes.enMarkdown

    $allowedDocsPaths = [System.Collections.Generic.List[string]]::new()
    [void]$allowedDocsPaths.Add('docs/docs/downloads.md')
    [void]$allowedDocsPaths.Add('docs/docs/en/downloads.md')
    $publicUpdatesDirectory = Join-Path -Path $repositoryRoot -ChildPath 'docs/docs/.vuepress/public/updates'
    if (Test-Path -LiteralPath $publicUpdatesDirectory -PathType Container) {
        [void]$allowedDocsPaths.Add('docs/docs/.vuepress/public/updates')
    }

    Write-Host '提交生成的文档变更...' -ForegroundColor Yellow
    & git add -- @($allowedDocsPaths)
    Assert-GitSuccess -Step '暂存文档变更'

    & git diff --cached --quiet -- @($allowedDocsPaths)
    if ($LASTEXITCODE -eq 0) {
        Write-Host '版本文档内容未变化，无需提交、合并或推送。' -ForegroundColor Yellow
        return
    }

    if ($LASTEXITCODE -ne 1) {
        throw '检查暂存文档变更失败，已中止'
    }

    & git commit -m "docs: update version $version documentation"
    Assert-GitSuccess -Step '提交文档变更'

    $branchAfterCommit = & git branch --show-current
    Assert-GitSuccess -Step '获取提交后的当前分支'
    if ($branchAfterCommit -ne $TargetBranch) {
        Write-Host "切换到 $TargetBranch 分支..." -ForegroundColor Yellow
        & git switch $TargetBranch
        Assert-GitSuccess -Step "切换到 $TargetBranch 分支"
    }

    Write-Host "将 master 合并到 $TargetBranch..." -ForegroundColor Yellow
    & git merge --no-ff master -m "Merge master into $TargetBranch"
    Assert-GitSuccess -Step "合并 master 到 $TargetBranch"

    Write-Host "推送 $TargetBranch 分支..." -ForegroundColor Yellow
    & git push origin $TargetBranch
    Assert-GitSuccess -Step "推送 $TargetBranch 分支"

    & git switch master
    Assert-GitSuccess -Step '返回 master 分支'

    Write-Host '版本文档生成、合并和推送已完成。' -ForegroundColor Green
}
finally {
    Pop-Location
}
