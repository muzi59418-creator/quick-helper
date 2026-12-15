# Native Z-order on transparent, off-screen fixture HWNDs. The foreground identity
# is synthetic. No real chat, browser, activation, content, hotkeys or clipboard.
param([string]$Dotnet='')
$ErrorActionPreference='Stop'
if (-not $Dotnet) {
    $Dotnet=Join-Path $env:USERPROFILE '.codex\tools\dotnet8\dotnet.exe'
    if (-not (Test-Path -LiteralPath $Dotnet)) {$Dotnet='dotnet'}
}
$repo=Split-Path -Parent $PSScriptRoot
$work=Join-Path $repo ('artifacts\dock-stack-'+[guid]::NewGuid().ToString('N').Substring(0,10))
$source=(New-Item -ItemType Directory -Path (Join-Path $work 'source')).FullName
Write-Output "Fixture: $work"
$oldTemp=$env:TEMP; $oldTmp=$env:TMP
try {
    $env:TEMP=$env:TMP=(New-Item -ItemType Directory -Path (Join-Path $work 'temp')).FullName
    Get-ChildItem -LiteralPath (Join-Path $repo 'src\ReplyMate') -File |
        Where-Object {$_.Extension -in '.cs','.xaml','.manifest' -or $_.Name -eq 'ReplyMate.csproj'} |
        Where-Object Name -ne 'App.xaml.cs' | Copy-Item -Destination $source
    Copy-Item -LiteralPath (Join-Path $repo 'src\ReplyMate\Assets') -Destination $source -Recurse
    Copy-Item -LiteralPath (Join-Path $repo 'tests\DockStack\Fixture.cs') -Destination $source
    function Adjust([string]$File,[string]$Find,[string]$Replacement) {
        $path=Join-Path $source $File
        $code=[IO.File]::ReadAllText($path)
        if (-not $code.Contains($Find)) {throw "Refresh fixture adapter: $Find"}
        [IO.File]::WriteAllText($path,$code.Replace($Find,$Replacement))
    }
    # Replace only in the throwaway copy. Same Tick, FollowForeground, Dock, hiding,
    # DPI, native SetWindowPos, GetWindow, IsIconic and visible-window checks.
    Adjust 'DesktopLink.cs' '[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();' 'public static IntPtr GetForegroundWindow() => DockFixture.Front;'
    Adjust 'DesktopLink.cs' 'if (pid==0 || (int)pid==Environment.ProcessId) return null;' 'if ((int)pid==Environment.ProcessId) return DockFixture.Recognize(hwnd); if (pid==0) return null;'
    # One negative-control step can reject a background HWND_TOP; all other calls remain native.
    Adjust 'DesktopLink.cs' '[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);' 'public static bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags) => DockFixture.Place(h,after,x,y,cx,cy,flags);'
    Adjust 'DesktopLink.cs' 'System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea' 'DockFixture.Area'
    Adjust 'DesktopLink.cs' 'System.Windows.Forms.Screen.FromHandle(target.Handle).WorkingArea' 'DockFixture.Area'
    Adjust 'MainWindow.xaml.cs' 'RegisterKeys(); if (enableWeChatQa' 'if (enableWeChatQa'
    Adjust 'MainWindow.xaml.cs' 'dingIntentTimer.Start();' ''
    Adjust 'MainWindow.xaml.cs' 'Loaded += RestoreWindowPosition;' ''
    $probe=[regex]::Match([IO.File]::ReadAllText((Join-Path $source 'MainWindow.xaml.cs')),
        'Task\.Run\(\(\) => DesktopLink\.FocusedComposer\(captured,[^()]*\)\)')
    if (-not $probe.Success) {throw 'Refresh fixture composer adapter.'}
    Adjust 'MainWindow.xaml.cs' $probe.Value 'Task.FromResult<AutomationElement?>(null)'
    Adjust 'SidebarShell.cs' 'tray.Visible = true;' 'tray.Visible = false;'
    # Only simulate icon availability; never register a tray icon or take desktop focus.
    Adjust 'SidebarShell.cs' 'tray?.Visible == true' 'tray != null && DockFixture.TrayReady'
    Adjust 'SidebarShell.cs' '        Activate();' '        // Non-activating test restore.'
    & $Dotnet build (Join-Path $source 'ReplyMate.csproj') --nologo -c Release -o (Join-Path $work 'app')
    if ($LASTEXITCODE) {throw 'Fixture build failed.'}
    $p=Start-Process -FilePath (Join-Path $work 'app\ReplyMate.exe') -WorkingDirectory $work -WindowStyle Hidden -PassThru
    if (-not $p.WaitForExit(30000)) {throw 'Fixture timed out.'}
    $report=Join-Path $work 'result.txt'
    Get-Content -LiteralPath $report -Encoding UTF8
    if ($p.ExitCode -ne 0) {throw "Dock stack fixture failed. See $report"}
}
finally {$env:TEMP=$oldTemp; $env:TMP=$oldTmp}
