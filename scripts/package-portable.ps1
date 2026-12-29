param(
    [Parameter(Mandatory)][string]$PlayerExe,
    [Parameter(Mandatory)][string]$AccessZip,
    [Parameter(Mandatory)][string]$ConfiguredSettings,
    [Parameter(Mandatory)][string]$OutputZip
)
$ErrorActionPreference = 'Stop'
$PlayerExe = (Resolve-Path -LiteralPath $PlayerExe).Path
$AccessZip = (Resolve-Path -LiteralPath $AccessZip).Path
$ConfiguredSettings = (Resolve-Path -LiteralPath $ConfiguredSettings).Path
$OutputZip = [IO.Path]::GetFullPath($OutputZip)
if (Test-Path -LiteralPath $OutputZip) { throw '输出已存在，拒绝覆盖。' }
$expected = 'B7BCA6CF1B9FA65EACF7BA871ECD9859B4303C96BFA6BD329BBA05B24BD0416E'
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $AccessZip).Hash -ne $expected) { throw 'Windows接入包摘要与已验证版本不符。' }
$original = Get-Content -LiteralPath $ConfiguredSettings -Raw -Encoding utf8 | ConvertFrom-Json
if (!$original.serverHost -or !$original.serverPreset -or $original.serverPreset.port -lt 1 -or $original.serverPreset.port -gt 65535 -or $original.serverPreset.certificateSha256 -notmatch '^[A-Fa-f0-9]{64}$' -or $original.serverPreset.pvfSha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw '公开服务器预置不完整。' }
$stage = Join-Path ([IO.Path]::GetDirectoryName($OutputZip)) ('portable-stage-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -LiteralPath $PlayerExe -Destination (Join-Path $stage 'DOFLauncher.exe')
$settings = [ordered]@{
    title = '阿拉德 · DOF'; channel = '100cn-stable'; installDirectory = '.'; serverHost = [string]$original.serverHost
    serverPreset = [ordered]@{ port = [int]$original.serverPreset.port; certificateSha256 = [string]$original.serverPreset.certificateSha256; pvfSha256 = [string]$original.serverPreset.pvfSha256 }
    manifestUrl = ''; updatePublicKeyPem = ''; communityUrl = ''; hostPath = ''
    gamePath = '客户端/DNF.exe'; pvfPath = '客户端/Script.pvf'; endpointPath = '客户端/remote100.json'; developmentLoopbackHttp = $false
}
$settings | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $stage 'launcher.settings.json') -Encoding utf8
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($AccessZip)
try {
    $stagePrefix = $stage.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    foreach ($entry in $archive.Entries) {
        if (!$entry.Name -or $entry.FullName -notmatch '^服务端/(单机通信|运行库)/') { continue }
        $destination = $entry.FullName -replace '^服务端/', 'Runtime/'
        $target = [IO.Path]::GetFullPath((Join-Path $stage $destination))
        if (!$target.StartsWith($stagePrefix, [StringComparison]::OrdinalIgnoreCase)) { throw '接入包路径越界。' }
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
    }
} finally { $archive.Dispose() }
@('# DOFLauncher 100CN 便携版', '', '1. 解压到任意有写权限的目录，并直接双击 DOFLauncher.exe。', '2. 第一次点击设置，浏览并选择配套100CN客户端的“客户端\DNF.exe”。登录器直接使用 Runtime 中的组件，游戏和登录器可以位于不同磁盘。', '3. 服务器资料已预置。输入自己的账号密码后开始游戏。', '', '不向游戏复制组件。登录器依赖不完整时请重新解压完整包。', '', '游戏本体、PVF/NPK等资源不包含在本包，请使用已有的合法配套客户端。配套接入要求发行版根目录含“客户端”文件夹；客户端无需与本登录器同目录。', '', '接入组件由维护者提供的上游 Windows 接入 ZIP 提取，保留其附带许可和第三方通知。此包不含私钥、玩家数据或密码。') | Set-Content -LiteralPath (Join-Path $stage '使用说明.md') -Encoding utf8
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $OutputZip, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
Write-Output ('STAGE=' + $stage)
Get-FileHash -Algorithm SHA256 -LiteralPath $OutputZip
