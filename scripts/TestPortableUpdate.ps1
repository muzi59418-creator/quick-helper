# Requires Windows x64, PowerShell 7 and .NET 8. Builds two isolated, synthetic releases.
# No production endpoint, chat client, desktop clicks or installed user directory is used.
param([string]$Dotnet = '')
$ErrorActionPreference = 'Stop'
if (-not $Dotnet) {
    $Dotnet = Join-Path $env:USERPROFILE '.codex\tools\dotnet8\dotnet.exe'
    if (-not (Test-Path -LiteralPath $Dotnet)) { $Dotnet = 'dotnet' }
}
$repo = Split-Path -Parent $PSScriptRoot
$workspace = Join-Path $repo ('artifacts\updater-fixture-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$source = Join-Path $workspace 'src'
New-Item -ItemType Directory -Path $source -Force | Out-Null
Write-Output "Fixture: $workspace"
$env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path (Join-Path $workspace 'temp')).FullName
Get-ChildItem -LiteralPath (Join-Path $repo 'src\ReplyMate') -File | Where-Object Extension -in '.cs','.xaml','.csproj','.manifest' | Copy-Item -Destination $source
Copy-Item -LiteralPath (Join-Path $repo 'src\ReplyMate\Assets') -Destination $source -Recurse
Copy-Item -LiteralPath (Join-Path $repo 'tests\PortableUpdate\Fixture.cs') -Destination $source
function Adjust([string]$File,[string]$Find,[string]$Replacement) {
    $path = Join-Path $source $File
    $code = [IO.File]::ReadAllText($path)
    if (-not $code.Contains($Find)) { throw "Refresh temporary fixture adapter: $Find" }
    [IO.File]::WriteAllText($path, $code.Replace($Find, $Replacement))
}
# Only instrument throwaway copies. Keep the tray command, modal dialog, download,
# checks, actual running-image swap, process launch, lock and handoff unchanged.
Adjust 'UpdateDialog.cs' 'internal sealed class UpdateDialog' 'internal sealed partial class UpdateDialog'
Adjust 'UpdateDialog.cs' 'readonly UpdateFeed feed = new();' 'readonly UpdateFeed feed = new(new FixtureFeed());'
Adjust 'UpdateDialog.cs' 'Content = layout;' 'Opacity=0; ShowActivated=false; ShowInTaskbar=false; Content = layout;'
Adjust 'Dialogs.cs' 'Title = "设置"; Width = 588;' 'Opacity=0; ShowActivated=false; ShowInTaskbar=false; Title = "设置"; Width = 588;'
Adjust 'App.xaml.cs' 'MainWindow = window;' 'window.Opacity=0; window.ShowActivated=false; window.ShowInTaskbar=false; MainWindow = window;'
Adjust 'App.xaml.cs' '!isolatedQa && !visibleDraftTrial,arrow);' 'false,arrow);'
Adjust 'SidebarShell.cs' 'tray.Visible = true;' 'tray.Visible = false;'
Adjust 'SidebarShell.cs' '        Activate();' '        // Hidden fixture'
Adjust 'UpdateHandoff.cs' 'window.Opacity = 1;' 'window.Opacity = 0;'
Adjust 'UpdateHandoff.cs' 'window.Activate();' '// Hidden fixture'
Adjust 'MainWindow.xaml.cs' 'if (!AppEdition.WeChatOnly) dingIntentTimer.Start();' ''
Adjust 'MainWindow.xaml.cs' 'timer.Start();' ''
Adjust 'MainWindow.xaml.cs' 'if (handle == IntPtr.Zero) return;' 'if (handle == IntPtr.Zero || FixtureFeed.Root.Length > 0) return;'
foreach ($sequence in 9,10) {
    $build = Join-Path $workspace "version$sequence"
    & $Dotnet publish (Join-Path $source 'ReplyMate.csproj') -c Release -r win-x64 --self-contained true "-p:Version=91.0.0-preview.$sequence" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $build --nologo
    if ($LASTEXITCODE) { throw 'Fixture build failed.' }
}
foreach ($sequence in 10,11) {
    $name = "quick-helper-91.0.0-preview.$sequence-win-x64"
    $package = Join-Path $workspace $name
    $app = (New-Item -ItemType Directory -Path (Join-Path $package 'app') -Force).FullName
    Copy-Item -LiteralPath (Join-Path $workspace 'version10\ReplyMate.exe') -Destination $app
    foreach ($file in 'app\.quick-helper-portable-preview','CHANGELOG.md','Start-Preview.cmd') {
        New-Item -ItemType File -Path (Join-Path $package $file) | Out-Null
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($package, "$package.zip", [IO.Compression.CompressionLevel]::NoCompression, $true)
    [IO.File]::WriteAllText("$package.zip.sha256", (Get-FileHash -LiteralPath "$package.zip" -Algorithm SHA256).Hash)
}
foreach ($scenario in 'wechat-success','wechat-legacy','wechat-unsaved','rollback','success','corrupt','wrong-version','older','equal','offline','missing-sha','cancel') {
    $dir = Join-Path $workspace $scenario
    $app = (New-Item -ItemType Directory -Path (Join-Path $dir 'app') -Force).FullName
    [IO.File]::WriteAllText((Join-Path $dir 'fixture.txt'), $scenario)
    New-Item -ItemType File -Path (Join-Path $app '.quick-helper-portable-preview') | Out-Null
    $editionMarker = Join-Path $app '.quick-helper-wechat-only'
    if ($scenario.StartsWith('wechat-')) { New-Item -ItemType File -Path $editionMarker | Out-Null }
    $exe = Join-Path $app 'ReplyMate.exe'
    Copy-Item -LiteralPath (Join-Path $workspace 'version9\ReplyMate.exe') -Destination $exe
    $process = Start-Process -FilePath $exe -WorkingDirectory $app -WindowStyle Hidden -PassThru
    if (-not $process.WaitForExit(85000)) { throw "Timeout: $scenario" }
    $result = Join-Path $dir 'result.txt'
    for ($i=0; $i -lt 80 -and -not (Test-Path -LiteralPath $result); $i++) { Start-Sleep -Milliseconds 100 }
    if (-not (Test-Path -LiteralPath $result)) { throw "No result: $scenario ($($process.ExitCode))" }
    $status = [IO.File]::ReadAllText($result)
    $version = if ($scenario -in 'success','wechat-success') { 10 } else { 9 }
    if ((Test-Path -LiteralPath $editionMarker) -ne $scenario.StartsWith('wechat-')) { throw 'Unexpected edition change.' }
    $expected = Join-Path $workspace "version$version\ReplyMate.exe"
    if ($status -ne 'PASS' -or $process.ExitCode -ne 0 -or (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $expected).Hash) {
        throw "$scenario $status; exit $($process.ExitCode)"
    }
    Write-Output "PASS $scenario"
}
