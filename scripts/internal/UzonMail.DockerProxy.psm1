Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'UzonMail.Build.psm1')

$script:WindowsProxyPort = 7890
$script:ProxyProbeTimeoutSeconds = 2

function Test-WindowsProxyPort {
    $client = [System.Net.Sockets.TcpClient]::new()
    $cancellation = [System.Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds($script:ProxyProbeTimeoutSeconds))
    try {
        [void]$client.ConnectAsync('127.0.0.1', $script:WindowsProxyPort, $cancellation.Token).AsTask().GetAwaiter().GetResult()
        return $true
    }
    catch [System.Net.Sockets.SocketException] { return $false }
    catch [System.OperationCanceledException] { return $false }
    finally {
        $client.Dispose()
        $cancellation.Dispose()
    }
}

function Test-WslProxyPort {
    param([string]$ProxyHost, [string]$Distribution)

    $quotedHost = ConvertTo-BashSingleQuotedValue -Value $ProxyHost
    # 把连接拒绝和超时转换成探测结果，其余执行错误保留为失败。
    $probe = "timeout $script:ProxyProbeTimeoutSeconds bash -c " +
        '''exec 3<>/dev/tcp/$1/$2'' -- ' + $quotedHost + " $script:WindowsProxyPort" +
        ' >/dev/null 2>&1; result=$?; case "$result" in 0) echo available;; 1|124) echo unavailable;; *) exit "$result";; esac'
    $result = (Invoke-WslBuildCommand -Distribution $Distribution -BashCommand $probe | Out-String).Trim()
    if ($result -notin @('available', 'unavailable')) {
        throw "WSL 代理探测返回了无法识别的结果：$result"
    }
    return $result -eq 'available'
}

function Get-WslWindowsProxyHost {
    param([string]$Distribution)

    if (Test-WslProxyPort -ProxyHost '127.0.0.1' -Distribution $Distribution) {
        return '127.0.0.1'
    }
    # mirrored 的默认网关可能是物理路由器，只在 NAT 模式下把网关当作 Windows。
    $modeCommand = 'if command -v wslinfo >/dev/null 2>&1; then wslinfo --networking-mode; else echo unknown; fi'
    $mode = (Invoke-WslBuildCommand -Distribution $Distribution -BashCommand $modeCommand | Out-String).Trim()
    if ($mode -ne 'nat') { return $null }

    $gatewayCommand = 'ip -4 route show default | awk ''NR == 1 {print $3}'''
    $gateway = (Invoke-WslBuildCommand -Distribution $Distribution -BashCommand $gatewayCommand | Out-String).Trim()
    $address = $null
    if (-not [System.Net.IPAddress]::TryParse($gateway, [ref]$address)) {
        throw "无法解析 WSL NAT 的 Windows 网关地址：$gateway"
    }
    if (Test-WslProxyPort -ProxyHost $gateway -Distribution $Distribution) { return $gateway }
    return $null
}

function Get-DockerProxyBuildArguments {
    <#
    .SYNOPSIS
    探测 Windows 7890 HTTP 代理，返回仅供 docker build 使用的参数数组。
    .DESCRIPTION
    连接拒绝或两秒超时表示直连。WSL 执行异常继续抛出。
    显式覆盖所有预定义代理参数，避免 Docker 客户端注入过期代理或绕过规则。
    #>
    param([Parameter(Mandatory = $true)][pscustomobject]$DockerEnvironment)

    $proxyHost = $null
    if ($DockerEnvironment.UseWsl) {
        $proxyHost = Get-WslWindowsProxyHost -Distribution $DockerEnvironment.Distribution
    }
    elseif (Test-WindowsProxyPort) {
        $proxyHost = 'host.docker.internal'
    }

    $proxyUrl = ''
    if ($proxyHost) {
        $proxyUrl = "http://${proxyHost}:$script:WindowsProxyPort"
        Write-BuildMessage -Message "Docker 构建依赖安装使用代理：$proxyUrl"
        if ($proxyHost -eq '127.0.0.1') {
            '--network'
            'host'
        }
    }
    else {
        Write-BuildMessage -Message '未检测到可用的 Windows 7890 代理，Docker 构建依赖安装使用直连'
    }
    foreach ($name in @('HTTP_PROXY', 'http_proxy', 'HTTPS_PROXY', 'https_proxy')) {
        '--build-arg'
        "$name=$proxyUrl"
    }
    foreach ($name in @('ALL_PROXY', 'all_proxy', 'FTP_PROXY', 'ftp_proxy', 'NO_PROXY', 'no_proxy')) {
        '--build-arg'
        "$name="
    }
}

Export-ModuleMember -Function Get-DockerProxyBuildArguments
