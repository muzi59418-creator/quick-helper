# Read-only. Run with the PID of the isolated ReplyMate and the existing chat process.
# Optional: -ChromeId 1234 -Samples 80 -IntervalMs 250; manually switch chat -> Chrome -> same chat.
# If a process has more than one top-level window, supply its known MainWindowHandle too.
# No titles/content, screenshots, input, clipboard, foreground activation or window repositioning.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$PanelId, [Parameter(Mandatory)][int]$ChatId, [int]$ChromeId,
    [long]$PanelHandle, [long]$ChatHandle, [long]$ChromeHandle,
    [ValidateRange(1,1200)][int]$Samples=1, [ValidateRange(100,5000)][int]$IntervalMs=250
)
$ErrorActionPreference='Stop'
if (-not ('QuickHelperQa.StackProbe' -as [type])) {
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace QuickHelperQa {
    public static class StackProbe {
        [StructLayout(LayoutKind.Sequential)] public struct Box {
            public int L,T,R,B;
            public int W { get {return R-L;} }
            public int H { get {return B-T;} }
            public override string ToString() {return L+","+T+" "+W+"x"+H;}
        }
        [StructLayout(LayoutKind.Sequential)] struct Point {public int X,Y;}
        [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr mode);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint op);
        [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h,int op);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Box b);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint op);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,uint which,out Box v,int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,uint which,out int v,int size);
        public static int OwnerPid(IntPtr h) {
            uint id; GetWindowThreadProcessId(h,out id); return (int)id;
        }
        public static bool Topmost(IntPtr h) {return (GetWindowLongW(h,-20) & 8)!=0;}
        public static string State(IntPtr h) {
            if (h==IntPtr.Zero) return "Unspecified";
            if (IsIconic(h)) return "Minimized";
            if (!IsWindowVisible(h)) return "Hidden";
            int cloaked;
            if (DwmGetWindowAttribute(h,14,out cloaked,4)==0 && cloaked!=0) return "Cloaked";
            return "Visible";
        }
        public static Box Frame(IntPtr h) {
            Box b;
            if (DwmGetWindowAttribute(h,9,out b,16)!=0 && !GetWindowRect(h,out b))
                throw new InvalidOperationException("Window frame unavailable");
            if (b.W<=0 || b.H<=0) throw new InvalidOperationException("Invalid frame");
            return b;
        }
        // Bounded walk over anonymous HWNDs only. Return unknown rather than guessing.
        public static string Order(IntPtr panel,IntPtr reference) {
            for (uint op=2;op<=3;op++) {
                var h=panel;
                for (int n=0;n<1024;n++) {
                    h=GetWindow(h,op);
                    if (h==IntPtr.Zero || h==panel) break;
                    if (h==reference) return op==2 ? "Above" : "Below";
                }
            }
            return "Unknown";
        }
        public static int PanelHits(IntPtr panel,Box b) {
            int count=0;
            for (int row=1;row<10;row+=2)
            for (int col=1;col<6;col+=2) {
                var p=new Point {X=b.L+b.W*col/6,Y=b.T+b.H*row/10};
                if (GetAncestor(WindowFromPoint(p),2)==panel) count++;
            }
            return count;
        }
    }
}
"@
}
function Resolve-Window([int]$Owner,[long]$Handle,[string[]]$Expected) {
    $proc=Get-Process -Id $Owner
    if ($proc.ProcessName -notin $Expected) {throw "Unexpected process type; expected $Expected."}
    $h=if ($Handle) {[intptr]$Handle} else {$proc.MainWindowHandle}
    if (-not $h -or [QuickHelperQa.StackProbe]::OwnerPid($h) -ne $Owner) {
        throw "Missing or mismatched window for $Expected. Specify its current PID and handle."
    }
    return $h
}
$panel=Resolve-Window $PanelId $PanelHandle @('ReplyMate')
$chat=Resolve-Window $ChatId $ChatHandle @('WeChat','Weixin','WXWork','DingTalk')
$chrome=[intptr]::Zero
if ($ChromeId) {$chrome=Resolve-Window $ChromeId $ChromeHandle @('chrome')}
elseif ($ChromeHandle) {throw 'Specify ChromeId when using ChromeHandle.'}
for ($i=0;$i -lt $Samples;$i++) {
    if ($i) {Start-Sleep -Milliseconds $IntervalMs}
    $dpi=[QuickHelperQa.StackProbe]::SetThreadDpiAwarenessContext([intptr](-4))
    if ($dpi -eq [intptr]::Zero) {throw 'Per-monitor DPI context unavailable; cannot compare pixels.'}
    try {
        if ([QuickHelperQa.StackProbe]::OwnerPid($panel) -ne $PanelId -or
            [QuickHelperQa.StackProbe]::OwnerPid($chat) -ne $ChatId -or
            ($ChromeId -and [QuickHelperQa.StackProbe]::OwnerPid($chrome) -ne $ChromeId)) {
            throw 'Observed window was destroyed or replaced; reselect before continuing.'
        }
        $fg=[QuickHelperQa.StackProbe]::GetForegroundWindow()
        $front=if ($fg -eq [intptr]::Zero) {'None'} elseif ($fg -eq $chat) {'Chat'}
            elseif ($fg -eq $panel) {'Panel'} elseif ($fg -eq $chrome) {'Chrome'}
            elseif ([QuickHelperQa.StackProbe]::OwnerPid($fg) -eq $ChatId) {'OtherChatWindow'}
            elseif ([QuickHelperQa.StackProbe]::OwnerPid($fg) -eq $PanelId) {'OtherPanelWindow'}
            else {'Other'}
        $result=[ordered]@{
            Time=[DateTime]::Now.ToString('HH:mm:ss.fff'); Front=$front
            Chat=[QuickHelperQa.StackProbe]::State($chat); Panel=[QuickHelperQa.StackProbe]::State($panel)
            Chrome=[QuickHelperQa.StackProbe]::State($chrome); Topmost=[QuickHelperQa.StackProbe]::Topmost($panel)
            ChatBox=$null; PanelBox=$null; EdgeGap=$null; TopDelta=$null; HeightDelta=$null
            PanelVsChat=$null; ChromeOverlap=$null; PanelVsChrome=$null; PanelHitsOf15=$null
            ChatTopmost=[QuickHelperQa.StackProbe]::Topmost($chat); ChromeTopmost=$null; ChatVsChrome=$null
        }
        if ($result.Chat -eq 'Visible') {$c=[QuickHelperQa.StackProbe]::Frame($chat); $result.ChatBox=$c.ToString()}
        if ($result.Chrome -eq 'Visible') {
            $result.ChromeTopmost=[QuickHelperQa.StackProbe]::Topmost($chrome)
            if ($result.Chat -eq 'Visible') { $result.ChatVsChrome=[QuickHelperQa.StackProbe]::Order($chat,$chrome) }
        }
        if ($result.Panel -eq 'Visible') {
            $p=[QuickHelperQa.StackProbe]::Frame($panel); $result.PanelBox=$p.ToString()
            $result.PanelHitsOf15=[QuickHelperQa.StackProbe]::PanelHits($panel,$p)
            if ($result.Chat -eq 'Visible') {
                $result.EdgeGap=[Math]::Max($p.L-$c.R,$c.L-$p.R)
                $result.TopDelta=$p.T-$c.T; $result.HeightDelta=$p.H-$c.H
                $result.PanelVsChat=[QuickHelperQa.StackProbe]::Order($panel,$chat)
            }
            if ($result.Chrome -eq 'Visible') {
                $b=[QuickHelperQa.StackProbe]::Frame($chrome)
                $result.ChromeOverlap=($p.R -gt $b.L -and $p.L -lt $b.R -and $p.B -gt $b.T -and $p.T -lt $b.B)
                $result.PanelVsChrome=[QuickHelperQa.StackProbe]::Order($panel,$chrome)
            }
        }
        $result['FrontStable']=([QuickHelperQa.StackProbe]::GetForegroundWindow() -eq $fg)
    } finally { [void][QuickHelperQa.StackProbe]::SetThreadDpiAwarenessContext($dpi) }
    [pscustomobject]$result
}
