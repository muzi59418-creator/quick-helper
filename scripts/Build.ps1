param([string]$Dotnet = '', [switch]$Publish)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$version = '0.2.6'
if (-not $Dotnet) {
    $localSdk = Join-Path $env:USERPROFILE '.codex\tools\dotnet8\dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) { $Dotnet = $localSdk } else { $Dotnet = 'dotnet' }
}
$project = Join-Path $projectRoot 'src\ReplyMate\ReplyMate.csproj'
& $Dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw '程序编译失败。' }
$artifacts = Join-Path $projectRoot 'artifacts'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
$testExe = Join-Path $projectRoot 'src\ReplyMate\bin\Release\net8.0-windows\ReplyMate.exe'
$reportPath = Join-Path $artifacts 'self-test.json'
$testRun = Start-Process -FilePath $testExe -ArgumentList @('--self-test','--report',('"' + $reportPath + '"')) -WindowStyle Hidden -Wait -PassThru
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
Write-Output ('自动检查：通过 ' + $report.passed + ' 项；失败 ' + $report.failed + ' 项。')
if ($testRun.ExitCode -ne 0 -or $report.failed -ne 0) { throw ('检查未通过，请查看 ' + $reportPath) }
if ($Publish) {
    $destination = Join-Path $projectRoot ('releases\preview-' + $version)
    & $Dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $destination --nologo
    if ($LASTEXITCODE -ne 0) { throw '打包失败。' }
    $releaseExe = Join-Path $destination 'ReplyMate.exe'
    $releaseReport = Join-Path $artifacts 'release-self-test.json'
    $releaseRun = Start-Process -FilePath $releaseExe -ArgumentList @('--self-test','--report',('"' + $releaseReport + '"')) -WindowStyle Hidden -Wait -PassThru
    if ($releaseRun.ExitCode -ne 0) { throw '发布文件的独立检查未通过。' }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs\使用说明.md') -Destination (Join-Path $destination '使用说明.md') -Force
    Copy-Item -LiteralPath (Join-Path $projectRoot 'CHANGELOG.md') -Destination (Join-Path $destination 'CHANGELOG.md') -Force
    $zipPath = Join-Path $projectRoot ('releases\快捷小助手-' + $version + '-预览版.zip')
    Compress-Archive -LiteralPath $destination -DestinationPath $zipPath -Force
    [ordered]@{
        Algorithm = 'SHA256'
        Version = $version + '-preview.1'
        File = ('releases/preview-' + $version + '/ReplyMate.exe')
        Hash = (Get-FileHash -LiteralPath $releaseExe -Algorithm SHA256).Hash
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $artifacts 'release-sha256.json') -Encoding utf8
    Write-Output ('预览版已生成：' + $releaseExe)
}
