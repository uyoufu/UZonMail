$repositoryRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$modulePath = Join-Path $repositoryRoot 'scripts/internal/UzonMail.ReleaseNotes.psm1'
Import-Module $modulePath -Force

function New-FakeReleaseCli {
    param([string]$Directory)
    New-Item -ItemType Directory $Directory -Force | Out-Null
    $source = @'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
if ($args -contains '--help') {
    if ($env:UZONMAIL_RELEASE_TEST_MODE -eq 'incompatible') { '--unknown'; exit 0 }
    '--sandbox --output-schema --output-last-message --format'
    exit 0
}
$inputText = [Console]::In.ReadToEnd()
[IO.File]::WriteAllText((Join-Path $env:UZONMAIL_RELEASE_TEST_LOG 'input.txt'), $inputText)
[IO.File]::WriteAllText((Join-Path $env:UZONMAIL_RELEASE_TEST_LOG 'arguments.json'), (ConvertTo-Json @($args)))
[IO.File]::WriteAllText((Join-Path $env:UZONMAIL_RELEASE_TEST_LOG 'pid.txt'), [string]$PID)
if ($env:UZONMAIL_RELEASE_TEST_MODE -eq 'fail') { [Console]::Error.Write('fixture failure'); exit 7 }
if ($env:UZONMAIL_RELEASE_TEST_MODE -eq 'timeout') { Start-Sleep -Seconds 30 }
if ($env:UZONMAIL_RELEASE_TEST_MODE -eq 'missing') { exit 0 }
if ($env:UZONMAIL_RELEASE_TEST_MODE -eq 'eventerror') { '{"type":"error","error":{"message":"fixture error"}}'; exit 0 }
$result = '{"zhMarkdown":"### Bug 修复\n\n1. 修复含有引号的中文问题","enMarkdown":"### Bug Fixes\n\n1. Fix a user''s issue"}'
if ($env:UZONMAIL_RELEASE_TEST_MODE -eq 'invalid') { $result = '{}' }
if ($args[0] -eq 'exec') {
    $resultIndex = [Array]::IndexOf($args, '--output-last-message') + 1
    [IO.File]::WriteAllText($args[$resultIndex], $result)
    'progress that must not be parsed as the response'
} else {
    '{"type":"step_start"}'
    @{type='text'; part=@{id='answer'; text='partial'}} | ConvertTo-Json -Compress
    @{type='text'; part=@{id='answer'; text=$result}} | ConvertTo-Json -Compress
}
'@
    foreach ($name in @('codex.ps1', 'opencode.ps1')) {
        Set-Content (Join-Path $Directory $name) $source -Encoding utf8
    }
}

function New-PublishFixture {
    param([string]$Root, [string]$Remote)
    New-Item -ItemType Directory "$Root/scripts/internal", "$Root/docs/docs/en" -Force | Out-Null
    Copy-Item "$repositoryRoot/scripts/publish.ps1", "$repositoryRoot/scripts/new-version-doc.ps1" "$Root/scripts"
    Copy-Item $modulePath, "$repositoryRoot/scripts/internal/update-version-doc.ps1" "$Root/scripts/internal"
    Set-Content "$Root/scripts/build.ps1" 'param($Target, [switch]$PushDockerImage, [switch]$UploadArtifacts)'
    Set-Content "$Root/scripts/internal/update-release-version.ps1" 'param($Version, $RepositoryRoot)'
    Set-Content "$Root/docs/docs/downloads.md", "$Root/docs/docs/en/downloads.md" "# Downloads`n`n## 0.1.0`n`nPrevious release"
    & git init --bare --quiet $Remote
    & git -C $Root init --quiet -b master
    & git -C $Root config user.email tests@example.com
    & git -C $Root config user.name 'Publish Tests'
    & git -C $Root add .
    & git -C $Root commit --quiet -m 'feat: baseline'
    & git -C $Root tag v0.1.0
    & git -C $Root branch docs
    Set-Content "$Root/feature.txt" 'feature'
    & git -C $Root add .
    & git -C $Root commit --quiet -m 'fix: correct user visible issue'
    & git -C $Root remote add origin $Remote
    & git -C $Root push --quiet origin master docs --tags
    if ($LASTEXITCODE -ne 0) { throw 'Could not initialize publish fixture' }
}

Describe 'Release notes CLI behavior' {
    BeforeEach {
        $originalPath = $env:PATH
        $originalLog = $env:UZONMAIL_RELEASE_TEST_LOG
        $originalMode = $env:UZONMAIL_RELEASE_TEST_MODE
        $cliDirectory = Join-Path $TestDrive 'fake cli'
        New-FakeReleaseCli $cliDirectory
        $env:PATH = "$cliDirectory$([IO.Path]::PathSeparator)$originalPath"
        $env:UZONMAIL_RELEASE_TEST_LOG = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory $env:UZONMAIL_RELEASE_TEST_LOG | Out-Null
        $env:UZONMAIL_RELEASE_TEST_MODE = ''
        $parameters = @{ RepositoryRoot=$TestDrive; Version='0.2.0'; PreviousVersionTag='v0.1.0'; GitLog='fix: 用户的 "引号" 与 $()'; TimeoutSeconds=10 }
    }
    AfterEach {
        $env:PATH = $originalPath
        $env:UZONMAIL_RELEASE_TEST_LOG = $originalLog
        $env:UZONMAIL_RELEASE_TEST_MODE = $originalMode
    }
    It 'uses Codex by default and reads only the final response file' {
        Assert-ReleaseNotesProvider
        $notes = Invoke-ReleaseNotesGeneration @parameters
        $notes.zhMarkdown | Should Match '中文'
        $notes.enMarkdown | Should Match "user's"
        $arguments = Get-Content "$env:UZONMAIL_RELEASE_TEST_LOG/arguments.json" -Raw | ConvertFrom-Json
        $arguments[0] | Should Be 'exec'
        ($arguments -join ' ') | Should Match 'read-only'
        $schemaIndex = [Array]::IndexOf($arguments, '--output-schema') + 1
        Test-Path $arguments[$schemaIndex] | Should Be $false
        Get-Content "$env:UZONMAIL_RELEASE_TEST_LOG/input.txt" -Raw | Should Match ([regex]::Escape($parameters.GitLog))
    }
    It 'selects OpenCode and replaces cumulative text snapshots' {
        Assert-ReleaseNotesProvider OpenCode
        (Invoke-ReleaseNotesGeneration @parameters -Provider OpenCode).zhMarkdown | Should Match '中文'
        $arguments = Get-Content "$env:UZONMAIL_RELEASE_TEST_LOG/arguments.json" -Raw | ConvertFrom-Json
        ($arguments -join ' ') | Should Be 'run --format json'
    }
    It 'reports provider and exit code and cleans response files on failure' {
        $env:UZONMAIL_RELEASE_TEST_MODE = 'fail'
        { Invoke-ReleaseNotesGeneration @parameters } | Should Throw 'Codex 生成发布说明失败：CLI 退出码 7'
        $arguments = Get-Content "$env:UZONMAIL_RELEASE_TEST_LOG/arguments.json" -Raw | ConvertFrom-Json
        Test-Path $arguments[5] | Should Be $false
    }
    It 'rejects invalid release notes from both providers' {
        $env:UZONMAIL_RELEASE_TEST_MODE = 'invalid'
        foreach ($provider in @('Codex', 'OpenCode')) {
            { Invoke-ReleaseNotesGeneration @parameters -Provider $provider } | Should Throw '只能包含'
        }
    }
    It 'terminates a timed out CLI' {
        $env:UZONMAIL_RELEASE_TEST_MODE = 'timeout'
        $parameters.TimeoutSeconds = 1
        { Invoke-ReleaseNotesGeneration @parameters } | Should Throw '超时'
        $childId = [int](Get-Content "$env:UZONMAIL_RELEASE_TEST_LOG/pid.txt")
        Get-Process -Id $childId -ErrorAction SilentlyContinue | Should Be $null
    }
    It 'rejects an incompatible CLI before generation' {
        $env:UZONMAIL_RELEASE_TEST_MODE = 'incompatible'
        { Assert-ReleaseNotesProvider } | Should Throw '不支持所需参数'
        Test-Path "$env:UZONMAIL_RELEASE_TEST_LOG/input.txt" | Should Be $false
    }
    It 'rejects a missing Codex response file' {
        $env:UZONMAIL_RELEASE_TEST_MODE = 'missing'
        { Invoke-ReleaseNotesGeneration @parameters } | Should Throw 'Codex 生成发布说明失败'
    }
    It 'rejects OpenCode error events even when the process exits successfully' {
        $env:UZONMAIL_RELEASE_TEST_MODE = 'eventerror'
        { Invoke-ReleaseNotesGeneration @parameters -Provider OpenCode } | Should Throw 'OpenCode 返回错误'
    }
    It 'publishes docs and tags master through the actual entry point' {
        $root = Join-Path $TestDrive 'release success'
        $remote = Join-Path $TestDrive 'success.git'
        New-PublishFixture $root $remote
        Push-Location $root
        try { & "$root/scripts/publish.ps1" '0.2.0' -ReleaseNotesTimeoutSeconds 10 }
        finally { Pop-Location }
        (& git -C $root branch --show-current) | Should Be 'master'
        (& git -C $root rev-parse v0.2.0) | Should Be (& git -C $root rev-parse master)
        (& git -C $remote rev-parse refs/tags/v0.2.0) | Should Be (& git -C $root rev-parse master)
        (& git -C $root rev-parse docs) | Should Not Be (& git -C $root rev-parse master)
        Get-Content "$root/docs/docs/en/downloads.md" -Raw | Should Match "user's issue"
    }
    It 'stops publication when the selected provider fails' {
        $root = Join-Path $TestDrive 'release failure'
        $remote = Join-Path $TestDrive 'failure.git'
        New-PublishFixture $root $remote
        $before = & git -C $remote rev-parse master
        $env:UZONMAIL_RELEASE_TEST_MODE = 'fail'
        Push-Location $root
        try {
            { & "$root/scripts/publish.ps1" '0.2.0' -ReleaseNotesProvider OpenCode } | Should Throw 'OpenCode'
        } finally { Pop-Location }
        (& git -C $remote rev-parse master) | Should Be $before
        @(& git -C $remote tag --list v0.2.0).Count | Should Be 0
        (Get-Content "$env:UZONMAIL_RELEASE_TEST_LOG/arguments.json" -Raw | ConvertFrom-Json)[0] | Should Be 'run'
    }
    It 'preserves existing version edits when the clean worktree check fails' {
        $root = Join-Path $TestDrive 'dirty release'
        New-PublishFixture $root (Join-Path $TestDrive 'dirty.git')
        $versionPath = 'src/web/src/config/app.config.ts'
        New-Item -ItemType Directory "$root/src/web/src/config" -Force | Out-Null
        Set-Content "$root/$versionPath" 'original'
        & git -C $root add $versionPath
        & git -C $root commit --quiet -m 'chore: version fixture'
        Set-Content "$root/$versionPath" 'user edit'
        Push-Location $root
        try { { & "$root/scripts/publish.ps1" '0.2.0' } | Should Throw '未提交变更' }
        finally { Pop-Location }
        (Get-Content "$root/$versionPath" -Raw).Trim() | Should Be 'user edit'
    }
}
