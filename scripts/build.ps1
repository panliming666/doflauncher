param([string]$Dotnet = 'dotnet', [string]$ServerConnectionFile = '')
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    & $Dotnet build DOFLauncher.slnx -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw '构建失败' }
    & $Dotnet run --project tests/DOFLauncher.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw '更新器验证失败' }
    & $Dotnet publish src/DOFLauncher.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/player --nologo
    if ($LASTEXITCODE -ne 0) { throw '玩家包生成失败' }
    & $Dotnet publish src/DOFLauncher.Publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/publisher --nologo
    if ($LASTEXITCODE -ne 0) { throw '发布工具生成失败' }
    $player = Join-Path $repo 'artifacts/player'
    $publisher = Join-Path $repo 'artifacts/publisher'
    Copy-Item -LiteralPath 'launcher.settings.example.json' -Destination (Join-Path $player 'launcher.settings.example.json')
    Copy-Item -LiteralPath 'README.md' -Destination (Join-Path $player '使用说明.md')
    Copy-Item -LiteralPath 'README.md' -Destination (Join-Path $publisher '发布说明.md')
    $playerFiles = @((Join-Path $player 'DOFLauncher.exe'),(Join-Path $player 'launcher.settings.example.json'),(Join-Path $player '使用说明.md'))
    if ($ServerConnectionFile) {
        & (Join-Path $publisher 'DOFLauncher.Publish.exe') preset-server --root $player --connection $ServerConnectionFile
        if ($LASTEXITCODE -ne 0) { throw '服务器预置失败，停止出包' }
        $playerFiles += (Join-Path $player 'launcher.settings.json')
    }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $playerZip = Join-Path $repo "artifacts/DOFLauncher-玩家测试包-$stamp.zip"
    $publisherZip = Join-Path $repo "artifacts/DOFLauncher-维护者工具-$stamp.zip"
    Compress-Archive -LiteralPath $playerFiles -DestinationPath $playerZip
    Compress-Archive -LiteralPath @((Join-Path $publisher 'DOFLauncher.Publish.exe'),(Join-Path $publisher '发布说明.md')) -DestinationPath $publisherZip
    Get-FileHash -Algorithm SHA256 -LiteralPath $playerZip,$publisherZip
} finally { Pop-Location }
