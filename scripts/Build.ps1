param([string]$Dotnet = '', [string]$OutputRoot = '', [switch]$Publish)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $projectRoot 'src\ReplyMate\ReplyMate.csproj'
[xml]$manifest = Get-Content -LiteralPath $project -Raw
$version = [string]($manifest.Project.PropertyGroup.Version | Select-Object -First 1)
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+-preview\.[0-9]+$') { throw 'Expected a preview version in ReplyMate.csproj.' }
if (-not $Dotnet) {
    $localSdk = Join-Path $env:USERPROFILE '.codex\tools\dotnet8\dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) { $Dotnet = $localSdk } else { $Dotnet = 'dotnet' }
}
if (-not $OutputRoot) { $OutputRoot = Join-Path $projectRoot 'artifacts' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null
function Invoke-SelfCheck([string]$Exe,[string]$Report) {
    $check = Start-Process -FilePath $Exe -ArgumentList ('--self-test --report "' + $Report + '"') -WindowStyle Hidden -Wait -PassThru
    $data = Get-Content -LiteralPath $Report -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($check.ExitCode -ne 0 -or $data.failed -ne 0 -or $data.passed -lt 100) { throw "Checks failed. See $Report." }
    Write-Output ("Checks: {0} passed, {1} failed." -f $data.passed,$data.failed)
}
& $Dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Invoke-SelfCheck (Join-Path $projectRoot 'src\ReplyMate\bin\Release\net8.0-windows\ReplyMate.exe') (Join-Path $OutputRoot 'self-test.json')
if (-not $Publish) { return }
$name = "quick-helper-$version-win-x64"
$stage = Join-Path $OutputRoot ('stage-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$built = Join-Path $stage 'build'
$portable = Join-Path $stage $name
$app = Join-Path $portable 'app'
New-Item -ItemType Directory -Path $app -Force | Out-Null
& $Dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $built --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
$exe = Join-Path $app 'ReplyMate.exe'
Copy-Item -LiteralPath (Join-Path $built 'ReplyMate.exe') -Destination $exe
New-Item -ItemType File -Path (Join-Path $app '.quick-helper-portable-preview') | Out-Null
[IO.File]::WriteAllText((Join-Path $portable 'Start-Preview.cmd'), ("@echo off" + [Environment]::NewLine + 'start "" "%~dp0app\ReplyMate.exe"' + [Environment]::NewLine))
Copy-Item -LiteralPath (Join-Path $projectRoot 'CHANGELOG.md') -Destination $portable
Invoke-SelfCheck $exe (Join-Path $OutputRoot 'release-self-test.json')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$tmp = Join-Path $stage "$name.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($portable,$tmp,[IO.Compression.CompressionLevel]::Optimal,$true)
$archive = [IO.Compression.ZipFile]::OpenRead($tmp)
try {
    $actual = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\','/') } | Sort-Object)
    $allowed = @("$name/app/.quick-helper-portable-preview","$name/app/ReplyMate.exe","$name/CHANGELOG.md","$name/Start-Preview.cmd") | Sort-Object
    if (Compare-Object $actual $allowed) { throw 'Unexpected artifact contents.' }
} finally { $archive.Dispose() }
$zip = Join-Path $OutputRoot "$name.zip"
Copy-Item -LiteralPath $tmp -Destination $zip -Force
$sum = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$sum  $name.zip" | Set-Content -LiteralPath (Join-Path $OutputRoot 'SHA256SUMS.txt') -Encoding ascii
Write-Output ("Packaged: $zip")
