[CmdletBinding()]
param(
    [string]$PvfPath = 'C:\Games\110CN\analysis-20261123\startup-recovery\pvf-candidates\20261125-festival2023-npcs\Script.pvf',
    [string]$ClientProfilePath = '',
    [string]$ReconstructedDnfPath = 'C:\Games\110CN\analysis-20261123\startup-recovery\reconstructed-candidate-20261123-221604\DNF.exe',
    [string]$OutputDirectory = '',
    [string]$NuGetPackages = '',
    [switch]$LauncherOnly,
    [switch]$IncludePayloadDnf,
    [string]$ClientAssets = $env:Launcher110AssetsDirectory
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (!$ClientProfilePath) {
    $ClientProfilePath = Join-Path $repoRoot 'Server/Data/Client110Profile.json'
}
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $repoRoot ('artifacts/CloudRelease110/' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null

# 全新检出不带客户端图片。优先使用显式目录或 UI110 已准备的素材。
$images = 'winbg.png','gamerole.png','aside-bg.png','btn-lg.png','btn-login.png','dnf-logo.png','window-controls.png'
if (!$ClientAssets) {
    $ClientAssets = Join-Path $PSScriptRoot 'UI110/artifacts/ClientAssets'
    if ($images | Where-Object { !(Test-Path -LiteralPath (Join-Path $ClientAssets $_) -PathType Leaf) }) {
        $clientRoot = Split-Path -Parent ([IO.Path]::GetFullPath($PvfPath))
        if (!(Test-Path -LiteralPath (Join-Path $clientRoot 'TCLS/ui/movie/static/media') -PathType Container)) {
            throw '请用 -PvfPath 指向完整客户端内的 Script.pvf，或用 -ClientAssets 指定七张登录器 PNG 所在目录。'
        }
        & (Join-Path $PSScriptRoot 'UI/Prepare-ClientAssets.ps1') -ClientDirectory $clientRoot -OutputDirectory $ClientAssets | Write-Host
    }
}
foreach ($image in $images) {
    if (!(Test-Path -LiteralPath (Join-Path $ClientAssets $image) -PathType Leaf)) {
        throw "登录器素材目录缺少 $image，请检查 -ClientAssets 指定的目录 $ClientAssets"
    }
}
$assets = (Resolve-Path -LiteralPath $ClientAssets).ProviderPath

$common = @(
    '-c', 'Release',
    '--self-contained', 'true',
    '-m:1', '/nr:false',
    '-p:NuGetAudit=false',
    '-p:DebugType=None',
    '-p:DebugSymbols=false'
)
if ($NuGetPackages) {
    $common += @(('-p:RestorePackagesPath=' + [IO.Path]::GetFullPath($NuGetPackages)), '--configfile', (Join-Path $PSScriptRoot 'NuGet.Offline.config'))
}

function Publish-Project([string]$Project, [string]$Runtime, [string]$Destination, [string[]]$Extra = @()) {
    Write-Host "Publishing $Project ($Runtime) -> $Destination"
    & dotnet publish $Project @common '-r' $Runtime ('-p:AppHostRuntimeIdentifier=' + $Runtime) '-o' $Destination @Extra
    if ($LASTEXITCODE -ne 0) { throw ('Publish failed: ' + $Project) }
}

# 1. 发布 Windows x64 单文件 110CN 云服登录器
$launcherRoot = Join-Path $outputRoot 'Launcher110'
Publish-Project (Join-Path $PSScriptRoot 'UI110/DNF110CloudLauncher.csproj') 'win-x64' $launcherRoot @(
    "-p:Launcher110AssetsDirectory=$assets",
    '-p:PublishSingleFile=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true'
)

if ($IncludePayloadDnf) {
    if (!(Test-Path -LiteralPath $ReconstructedDnfPath -PathType Leaf)) {
        throw "未找到 110CN 重建版 DNF.exe：$ReconstructedDnfPath"
    }
    $expectedHash = 'E33229FD15B3E331AC95D8ADD33F40BD8AAEFA9392C4BFB5173E51DE164DE22B'
    $actualHash = (Get-FileHash -LiteralPath $ReconstructedDnfPath -Algorithm SHA256).Hash
    if ($actualHash -ne $expectedHash) {
        throw "重建版 DNF.exe SHA256 不匹配：期望 $expectedHash，实际 $actualHash"
    }
    Copy-Item -LiteralPath $ReconstructedDnfPath -Destination (Join-Path $launcherRoot 'DNF.exe') -Force
}

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Deployment110/README-110CN.md') -Destination (Join-Path $launcherRoot 'README-110CN.md') -Force

if ($LauncherOnly) {
    Write-Output $outputRoot
    return
}

# 2. 发布 Linux x64 110CN 服务端与账号网关
if (!(Test-Path -LiteralPath $PvfPath -PathType Leaf)) {
    throw "未找到 110CN Script.pvf：$PvfPath"
}
if (!(Test-Path -LiteralPath $ClientProfilePath -PathType Leaf)) {
    throw "未找到 Client110Profile.json：$ClientProfilePath"
}

$cloudRoot = Join-Path $outputRoot 'CloudServer110'
$gameRoot = Join-Path $cloudRoot 'game'
$gatewayRoot = Join-Path $cloudRoot 'gateway'
$deltaBuilderRoot = Join-Path $cloudRoot 'tools/delta-builder'
Publish-Project (Join-Path $repoRoot 'Server/src/Serve100.Host/Serve100.Host.csproj') 'linux-x64' $gameRoot
Publish-Project (Join-Path $PSScriptRoot 'Gateway/HF100.CloudGateway.csproj') 'linux-x64' $gatewayRoot
Publish-Project (Join-Path $PSScriptRoot 'DeltaBuilder/DeltaBuilder.csproj') 'linux-x64' $deltaBuilderRoot @(
    '-p:PublishSingleFile=true',
    '-p:EnableCompressionInSingleFile=true'
)

[IO.Directory]::CreateDirectory((Join-Path $gameRoot 'config')) | Out-Null
[IO.Directory]::CreateDirectory((Join-Path $gameRoot 'Data/Pvf')) | Out-Null

# 拷贝基础 server.json 并启用 110CN 原生公网直连与固定 28xxx 端口
$serverConfig = Get-Content -LiteralPath (Join-Path $repoRoot 'Server/config/server.json') -Raw | ConvertFrom-Json
$serverConfig.Server.MaximumConnections = 128
$serverConfig.Server.Address = '0.0.0.0'
$serverConfig.Server | Add-Member -NotePropertyName CloudDirectEnabled -NotePropertyValue $true -Force
$serverConfig.Server | Add-Member -NotePropertyName Client110BridgeEnabled -NotePropertyValue $true -Force
$serverConfig.Server.ChannelPort = 28001
$serverConfig.Server.GamePort = 28019
if ($serverConfig.PSObject.Properties['Diagnostics']) {
    $serverConfig.Diagnostics | Add-Member -NotePropertyName FrameCapture -NotePropertyValue 'Errors' -Force
}
[IO.File]::WriteAllText((Join-Path $gameRoot 'config/server.json'), ($serverConfig | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))

# 生成 110CN 固定端口云服 local.json 模板（全部特殊/军团/团本频道固化到 28xxx，避免随机端口）
$local110 = [ordered]@{
    Server = [ordered]@{
        Address = '0.0.0.0'
        CloudDirectEnabled = $true
        Client110BridgeEnabled = $true
        ChannelPort = 28001
        GamePort = 28019
        AdditionalGameChannels = [ordered]@{
            '11'  = 28011
            '12'  = 28012
            '13'  = 28013
            '14'  = 28014
            '15'  = 28015
            '16'  = 28016
            '17'  = 28017
            '23'  = 28023
            '32'  = 28032
            '36'  = 28036
            '45'  = 28045
            '50'  = 28050
            '52'  = 28052
            '63'  = 28063
            '67'  = 28067
            '68'  = 28068
            '69'  = 28069
            '72'  = 28072
            '73'  = 28073
            '76'  = 28076
            '78'  = 28078
            '80'  = 28080
            '81'  = 28081
            '82'  = 28082
            '83'  = 28083
            '84'  = 28084
            '87'  = 28087
            '88'  = 28088
            '91'  = 28091
            '251' = 28501
            '252' = 28252
        }
    }
    Storage = [ordered]@{
        Provider = 'MySql'
        MySql = [ordered]@{
            Database = 'dnf110_cloud'
            ServerUuid = ''
            ConnectionStringEnvironmentVariable = 'S9A1_MYSQL_RUNTIME_CONNECTION'
            MaintenanceConnectionStringEnvironmentVariable = 'S9A1_MYSQL_MAINTENANCE_CONNECTION'
            DatabaseId = ''
        }
    }
    Resources = [ordered]@{
        Pvf = 'Data/Pvf/Script.pvf'
        ClientProfile = 'Data/Client110Profile.json'
        Version = '110'
    }
    Gameplay = [ordered]@{
        LocalAccountEnabled = $true
        RaidLobbiesEnabled = $true
        RaidBiddingDividendPolicy = 'ExcludeBuyer'
        ClientDelegatedCombatEnabled = $true
        DisableFixedExpirations = $true
        ChannelScript = 'Data/channel_info.etc'
        OperatorGmEnabled = $false
        GmAccounts = @()
    }
}
$localJson = $local110 | ConvertTo-Json -Depth 10
[IO.File]::WriteAllText((Join-Path $gameRoot 'config/local.json'), $localJson, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $gameRoot 'config/local.example.json'), $localJson, [Text.UTF8Encoding]::new($false))

# Data/Pvf 已创建，复制 Data 本身会在目标下多套一层 Data。
Get-ChildItem -LiteralPath (Join-Path $repoRoot 'Server/Data') -Force | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $gameRoot 'Data') -Recurse -Force
}
Copy-Item -LiteralPath $PvfPath -Destination (Join-Path $gameRoot 'Data/Pvf/Script.pvf') -Force
$pvfSkPath = Join-Path (Split-Path -Parent $PvfPath) 'sk.dat'
if (Test-Path -LiteralPath $pvfSkPath -PathType Leaf) {
    Copy-Item -LiteralPath $pvfSkPath -Destination (Join-Path $gameRoot 'Data/Pvf/sk.dat') -Force
} else {
    Remove-Item -LiteralPath (Join-Path $gameRoot 'Data/Pvf/sk.dat') -Force -ErrorAction SilentlyContinue
}
Copy-Item -LiteralPath $ClientProfilePath -Destination (Join-Path $gameRoot 'Data/Client110Profile.json') -Force

# 拷贝 Linux 部署脚本并统一转换为 LF 换行
$deployFiles = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Deployment110') -File
foreach ($file in $deployFiles) {
    $dest = Join-Path $cloudRoot $file.Name
    if ($file.Extension -eq '.sh') {
        $text = [IO.File]::ReadAllText($file.FullName).Replace("`r`n", "`n")
        [IO.File]::WriteAllText($dest, $text, [Text.UTF8Encoding]::new($false))
    } else {
        Copy-Item -LiteralPath $file.FullName -Destination $dest -Force
    }
}

Write-Output $outputRoot
