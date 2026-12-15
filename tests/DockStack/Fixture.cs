using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Threading;
using System.Threading.Tasks;
using static ReplyMate.DockFixture;

namespace ReplyMate;

// This class replaces App.xaml.cs in the test build only. It cannot launch the product.
public partial class App : Application
{
    private System.Threading.Mutex? instance=null;
    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            var store=new LibraryStore(Path.Combine(Environment.CurrentDirectory,"scratch"));
            store.Data.Settings.AutoAttach=true;
            store.Data.Settings.AttachWeChat=true;
            var panel=new MainWindow(store) {
                ShowActivated=false, Opacity=0, Left=Area.Left, Top=Area.Top
            };
            try { panel.RunDockFixture(); }
            finally { panel.Close(); }
            Log("DONE: synthetic foreground and identity; native HWND Z-order, visibility and minimization.");
            Environment.Exit(0);
        }
        catch (Exception ex) { Log("FAIL: "+ex); Environment.Exit(1); }
    }
}

internal static class DockFixture
{
    // The test never uses SetForegroundWindow, touches another process or enumerates captions.
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint ext,string cls,string title,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr menu,IntPtr instance,IntPtr data);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint key,byte alpha,uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint op);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr hwnd,int op);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int mode);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public static readonly System.Drawing.Rectangle Area=new(-12000,-10000,2200,1400);
    public static bool TrayReady;
    public static bool NoTaskbarButton(IntPtr panel)
    {
        int ex=GetWindowLongW(panel,-20);
        var owner=GetWindow(panel,4);
        return (ex & 0x40000)==0 && ((ex & 0x80)!=0 || (owner!=IntPtr.Zero && !DesktopLink.IsWindowVisible(owner)));
    }
    public static bool OwnedTaskbarCandidate(Window child,IntPtr parent)
    {
        // Create only the hidden HWND. No taskbar button or visible modal is opened by the test.
        var hwnd=new WindowInteropHelper(child).EnsureHandle();
        return child.ShowInTaskbar && GetWindow(hwnd,4)==parent && !DesktopLink.IsWindowVisible(hwnd)
            && (GetWindowLongW(hwnd,-20) & (0x40000|0x80))==0x40000; // APPWINDOW, not TOOLWINDOW
    }
    public static IntPtr DenyTopFor;
    public static int Denials;
    public static bool Place(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags)
    {
        Require((flags & 0x10)!=0 && after!=new IntPtr(-1),"Unexpected activation or global pin request.");
        if (h==DenyTopFor && after==IntPtr.Zero && (flags & 4)==0) { Denials++; return false; }
        return SetWindowPos(h,after,x,y,cx,cy,flags);
    }
    public static IntPtr Front, Chat, Browser;
    public static TargetWindow? Recognize(IntPtr h) => h==Browser ? null :
        new TargetWindow(h,Environment.ProcessId,"Weixin","synthetic","微信");
    public static void Log(string text) => File.AppendAllText("result.txt",text+Environment.NewLine);
    static void Require(bool ok,string reason) {if (!ok) throw new InvalidOperationException(reason);}
    public static void Check(bool ok,string label)
    {
        Require(ok,label);
        Log("PASS "+label);
    }
    public static void AssertNoActivation(IntPtr panel)
    {
        var real=GetForegroundWindow();
        Require(real!=panel && real!=Chat && real!=Browser,"Fixture unexpectedly acquired the desktop foreground.");
        Require((GetWindowLongW(panel,-20) & 8)==0,"Sidebar unexpectedly became topmost.");
    }
    public static bool Above(IntPtr a,IntPtr b)
    {
        for (var n=0;n<1024;n++)
        {
            b=GetWindow(b,3); // GW_HWNDPREV
            if (b==IntPtr.Zero) return false;
            if (b==a) return true;
        }
        throw new InvalidOperationException("Inconclusive Z order.");
    }
    public static void Bring(IntPtr h)
    {
        Front=h;
        Require(DesktopLink.SetWindowPos(h,IntPtr.Zero,0,0,0,0,0x0213),"Cannot arrange off-screen fixture.");
    }
    public static DesktopLink.Rect Bounds(IntPtr h)
    {
        Require(DesktopLink.GetWindowRect(h,out var box),"Window bounds unavailable.");
        return box;
    }
    // Separate UI queue for chat and browser, without any input-thread attachment.
    internal sealed class PeerThread : IDisposable
    {
        readonly Thread thread;
        public readonly Dispatcher Queue;
        public PeerThread()
        {
            var completed=new TaskCompletionSource<Dispatcher>();
            thread=new Thread(() => { completed.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); })
                { IsBackground=true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Queue=completed.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        public void Dispose()
        {
            Queue.BeginInvokeShutdown(DispatcherPriority.Send);
            Require(thread.Join(3000),"Fixture thread did not exit.");
        }
    }
    internal sealed class Fake : IDisposable
    {
        public readonly IntPtr H;
        readonly Dispatcher queue;
        public Fake(PeerThread host,int w,int h,IntPtr owner=default)
        {
            Require(!System.Windows.Forms.SystemInformation.VirtualScreen.IntersectsWith(Area),
                "Cannot reserve an off-screen test area.");
            queue=host.Queue;
            H=queue.Invoke(() => {
                // WS_EX_TOOLWINDOW | NOACTIVATE | TRANSPARENT | LAYERED, WS_POPUP, alpha=0.
                var hwnd=CreateWindowExW(0x080800A0,"STATIC","",0x80000000,Area.Left+70,Area.Top+30,w,h,
                    owner,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                Require(hwnd!=IntPtr.Zero && SetLayeredWindowAttributes(hwnd,0,0,2)
                    && DesktopLink.SetWindowPos(hwnd,IntPtr.Zero,0,0,0,0,0x0253)
                    && DesktopLink.IsWindowVisible(hwnd),"Could not create transparent fixture.");
                return hwnd;
            });
        }
        public void Minimize(bool minimize)
        {
            queue.Invoke(()=>ShowWindow(H,minimize?7:4)); // SW_SHOWMINNOACTIVE / SW_SHOWNOACTIVATE
            Require(DesktopLink.IsIconic(H)==minimize,"Minimize or restore failed.");
        }
        public void Dispose()=>queue.Invoke(()=>DestroyWindow(H));
    }
}

public partial class MainWindow
{
    internal void RunDockFixture()
    {
        using var host=new PeerThread();
        using var chat=new Fake(host,850,1100);
        using var browser=new Fake(host,2050,1300);
        Chat=chat.H; Browser=browser.H;
        Check(!ShowInTaskbar,"main window opts out of taskbar in product XAML before first show");
        Show();
        Check(NoTaskbarButton(handle),"visible main HWND has no taskbar eligibility");
        var settings=new SettingsDialog(store) { Owner=this };
        try { Check(OwnedTaskbarCandidate(settings,handle),"settings eligible for taskbar without breaking main ownership"); }
        finally { settings.Close(); }
        var editor=new EntryEditor(store,null,store.Data.Categories[0].Id) { Owner=this };
        try { Check(OwnedTaskbarCandidate(editor,handle),"owned new-entry editor is still independently taskbar eligible"); }
        finally { editor.Close(); }
        var prompt=new ThemedPrompt(this,"QA","QA");
        try { Check(!prompt.ShowInTaskbar && prompt.Owner==this,"small owned confirmations keep their own policy"); }
        finally { prompt.Close(); }
        tray ??=new System.Windows.Forms.NotifyIcon();
        HideWindow_Click(this,new RoutedEventArgs());
        Check(IsVisible && WindowState==WindowState.Normal,"unavailable tray cannot strand a taskbar-less window");
        var mainHwnd=handle;
        TrayReady=true;
        HideWindow_Click(this,new RoutedEventArgs());
        Check(!IsVisible && !DesktopLink.IsWindowVisible(handle),"hide button hides the full main window");
        ShowFromTray();
        Check(IsVisible && handle==mainHwnd && DesktopLink.IsWindowVisible(handle) && NoTaskbarButton(handle),
            "tray restore reuses the same HWND without reintroducing a taskbar button");
        AssertNoActivation(handle);
        void Step()
        {
            Tick(null,EventArgs.Empty);
            AssertNoActivation(handle);
        }
        Bring(Chat); Step();
        var bound=target;
        var docked=Bounds(handle);
        Check(bound?.Handle==Chat && IsVisible && Above(handle,Browser) && docked.Left==Bounds(Chat).Right &&
            docked.Height==Bounds(Chat).Height,"first foreground chat: panel docks to right edge at chat height");

        Bring(Browser); Step();
        Check(ReferenceEquals(bound,target) && Above(Browser,handle) && Bounds(Browser).Right>docked.Right,
            "browser detour: overlapping competitor remains above the panel");
        Bring(Chat);
        Check(Above(Chat,Browser) && Above(Browser,handle),"precondition: same chat above browser above panel");
        Step();
        Check(ReferenceEquals(bound,target) && Bounds(handle).Equals(docked) && Above(handle,Browser),
            "unchanged rectangle, same target: panel again above browser, not topmost or foreground");
        Bring(Browser); Step(); Bring(Chat);
        Check(Above(Chat,Browser) && Above(Browser,handle),"cross-thread detour precondition");
        // Model a denied background HWND_TOP request. Target-relative moves are still native.
        DenyTopFor=handle;
        try { Step(); } finally { DenyTopFor=IntPtr.Zero; }
        Check(Above(Chat,handle) && Above(handle,Browser) && ReferenceEquals(bound,target) && Bounds(handle).Equals(docked),
            "without HWND_TOP permission: chat above sidebar above browser");
        using (var owned=new Fake(host,720,520,Chat))
        {
            Bring(Browser); Bring(owned.H); Step();
            Check(ReferenceEquals(bound,target) && Above(Browser,handle),"owned transient does not rebind or raise panel");
        }
        using (var small=new Fake(host,180,140))
        {
            Bring(small.H); Step();
            Check(ReferenceEquals(bound,target) && Above(Browser,handle),"small transient does not rebind or raise panel");
        }
        Bring(Chat); Step();
        Bring(Browser); chat.Minimize(true); Step();
        Check(!IsVisible && hiddenByTarget && ReferenceEquals(bound,target),"chat minimized: panel hidden, binding retained");
        chat.Minimize(false); Bring(Chat); Step();
        Check(IsVisible && !hiddenByTarget && ReferenceEquals(bound,target) && Above(handle,Browser) && NoTaskbarButton(handle),
            "chat restored: panel visible above competitor without a taskbar button");
        Bring(Browser); chat.Minimize(true); Step();
        chat.Minimize(false); Bring(Browser); Step();
        Check(!IsVisible && hiddenByTarget && ReferenceEquals(bound,target),
            "background restore: no panel surfacing over the foreground browser");
        Front=IntPtr.Zero; Step();
        Check(!IsVisible && hiddenByTarget,"indeterminate foreground cannot re-show panel");
        Bring(Chat); Step();
        Check(IsVisible && !hiddenByTarget && ReferenceEquals(bound,target) && Above(handle,Browser),
            "return after background restore: same binding and panel shown above browser");
        var prefs=store.Data.Settings;
        void Disabled(string kind)
        {
            ApplyDockSettings();
            Bring(Browser); Bring(Chat); Step();
            Check(target==null && Above(Browser,handle),kind+" off: no following or panel lift");
        }
        prefs.AttachWeChat=false; Disabled("per-app");
        prefs.AttachWeChat=true; Step();
        Check(target?.Handle==Chat && Above(handle,Browser),"per-app on: rebind");
        prefs.AutoAttach=false; Disabled("master");
        prefs.AutoAttach=true; Step();
        Check(target?.Handle==Chat && Above(handle,Browser),"master on: rebind");
        Hide(); Bring(Browser); Step(); Bring(Chat); Step();
        Check(!IsVisible && !hiddenByTarget,"manual hide is not undone by a return to chat");
    }
}
