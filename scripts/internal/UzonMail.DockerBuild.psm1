Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'UzonMail.Build.psm1')
Import-Module (Join-Path $PSScriptRoot 'UzonMail.DockerProxy.psm1')

function Get-RemoteLinuxPackage {
    <#
    .SYNOPSIS
    下载并解包 Linux 发布包，返回临时根目录、服务目录和版本，调用方负责清理。
    #>
    param(
        [Parameter(Mandatory = $true)]
        [string]$DownloadUrl
    )

    $temporaryRoot = Join-Path -Path ([System.IO.Path]::GetTempPath()) -ChildPath "uzonmail-build-$([System.Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $temporaryRoot -Force | Out-Null

    try {
        $packagePath = Join-Path -Path $temporaryRoot -ChildPath 'linux-package.zip'
        Write-BuildMessage -Message "下载 Linux 安装包：$DownloadUrl"
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $packagePath -UseBasicParsing

        $extractedRoot = Join-Path -Path $temporaryRoot -ChildPath 'extracted'
        Expand-Archive -LiteralPath $packagePath -DestinationPath $extractedRoot -Force
        $dockerfile = Get-ChildItem -LiteralPath $extractedRoot -File -Filter 'Dockerfile' -Recurse | Select-Object -First 1
        if (-not $dockerfile) {
            throw '下载的 Linux 安装包中未找到 Dockerfile'
        }

        return [pscustomobject]@{
            TemporaryRoot    = $temporaryRoot
            ServiceDirectory = $dockerfile.DirectoryName
            Version          = Get-BuildFileVersion -FilePath (Join-Path -Path $dockerfile.DirectoryName -ChildPath 'UzonMailService.dll')
        }
    }
    catch {
        Remove-Item -LiteralPath $temporaryRoot -Recurse -Force -ErrorAction SilentlyContinue
        throw
    }
}

function Build-DockerImageInWsl {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ServiceDirectory,

        [Parameter(Mandatory = $true)]
        [string]$Version,

        [string]$Distribution,

        [switch]$PushImage,

        [string[]]$ProxyArguments = @()
    )

    $imageVersion = $Version -replace '\.0$', ''
    $imageName = Get-BuildImageName
    $versionedImage = "$imageName`:$imageVersion"
    $latestImage = "$imageName`:latest"
    $sourceDirectory = ConvertTo-WslPath -WindowsPath $ServiceDirectory -Distribution $Distribution
    $temporaryDirectory = New-WslDockerBuildContext -Distribution $Distribution

    $quotedSourceDirectory = ConvertTo-BashSingleQuotedValue -Value $sourceDirectory
    $quotedTemporaryDirectory = ConvertTo-BashSingleQuotedValue -Value $temporaryDirectory
    $quotedVersionedImage = ConvertTo-BashSingleQuotedValue -Value $versionedImage
    $quotedLatestImage = ConvertTo-BashSingleQuotedValue -Value $latestImage
    $quotedProxyArguments = ($ProxyArguments | ForEach-Object { ConvertTo-BashSingleQuotedValue -Value $_ }) -join ' '

    try {
        Write-BuildMessage -Message "复制 Docker 构建上下文至 WSL：$temporaryDirectory"
        Invoke-WslBuildCommand -Distribution $Distribution -BashCommand "cp -a $quotedSourceDirectory/. $quotedTemporaryDirectory/"
        Invoke-WslBuildCommand -Distribution $Distribution -BashCommand "docker build $quotedProxyArguments -t $quotedVersionedImage -f $quotedTemporaryDirectory/Dockerfile $quotedTemporaryDirectory"
        Invoke-WslBuildCommand -Distribution $Distribution -BashCommand "docker tag $quotedVersionedImage $quotedLatestImage"

        if ($PushImage) {
            Write-BuildMessage -Message "登录 Docker Registry 并推送 $versionedImage"
            Invoke-WslBuildCommand -Distribution $Distribution -BashCommand 'docker login'
            Invoke-WslBuildCommand -Distribution $Distribution -BashCommand "docker push $quotedVersionedImage"
            Invoke-WslBuildCommand -Distribution $Distribution -BashCommand "docker push $quotedLatestImage"
        }
    }
    finally {
        Remove-WslDockerBuildContext -TemporaryDirectory $temporaryDirectory -Distribution $Distribution
    }

    return @($versionedImage, $latestImage)
}

function New-WslDockerBuildContext {
    param([string]$Distribution)

    $directory = (Invoke-WslBuildCommand -Distribution $Distribution -BashCommand 'mktemp -d /tmp/uzonmail-docker-build-XXXXXX' | Out-String).Trim()
    if ([string]::IsNullOrWhiteSpace($directory) -or -not $directory.StartsWith('/tmp/uzonmail-docker-build-')) {
        throw '无法创建安全的 WSL Docker 临时目录'
    }
    return $directory
}

function Remove-WslDockerBuildContext {
    param([string]$TemporaryDirectory, [string]$Distribution)

    $quotedDirectory = ConvertTo-BashSingleQuotedValue -Value $TemporaryDirectory
    try {
        Invoke-WslBuildCommand -Distribution $Distribution -BashCommand "rm -rf $quotedDirectory"
    }
    catch {
        Write-BuildMessage -Level Warning -Message "无法清理 WSL 临时目录：$TemporaryDirectory。$($_.Exception.Message)"
    }
}

function Build-DockerImageLocally {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ServiceDirectory,

        [Parameter(Mandatory = $true)]
        [string]$Version,

        [switch]$PushImage,

        [string[]]$ProxyArguments = @()
    )

    $imageVersion = $Version -replace '\.0$', ''
    $imageName = Get-BuildImageName
    $versionedImage = "$imageName`:$imageVersion"
    $latestImage = "$imageName`:latest"

    $buildArguments = @('build') + $ProxyArguments + @('-t', $versionedImage, '-f', 'Dockerfile', '.')
    Invoke-BuildNativeCommand -Command docker -Arguments $buildArguments -WorkingDirectory $ServiceDirectory
    Invoke-BuildNativeCommand -Command docker -Arguments @('tag', $versionedImage, $latestImage)

    if ($PushImage) {
        Write-BuildMessage -Message "登录 Docker Registry 并推送 $versionedImage"
        Invoke-BuildNativeCommand -Command docker -Arguments @('login')
        Invoke-BuildNativeCommand -Command docker -Arguments @('push', $versionedImage)
        Invoke-BuildNativeCommand -Command docker -Arguments @('push', $latestImage)
    }

    return @($versionedImage, $latestImage)
}

function Build-DockerImage {
    <#
    .SYNOPSIS
    探测构建代理并在选定的本机或 WSL Docker 环境构建镜像，可选推送。
    #>
    param(
        [Parameter(Mandatory = $true)]
        [string]$ServiceDirectory,

        [Parameter(Mandatory = $true)]
        [string]$Version,

        [Parameter(Mandatory = $true)]
        [pscustomobject]$DockerEnvironment,

        [switch]$PushImage
    )

    $proxyArguments = @(Get-DockerProxyBuildArguments -DockerEnvironment $DockerEnvironment)
    if ($DockerEnvironment.UseWsl) {
        return Build-DockerImageInWsl -ServiceDirectory $ServiceDirectory -Version $Version -Distribution $DockerEnvironment.Distribution -PushImage:$PushImage -ProxyArguments $proxyArguments
    }

    return Build-DockerImageLocally -ServiceDirectory $ServiceDirectory -Version $Version -PushImage:$PushImage -ProxyArguments $proxyArguments
}

Export-ModuleMember -Function Build-DockerImage, Get-RemoteLinuxPackage

