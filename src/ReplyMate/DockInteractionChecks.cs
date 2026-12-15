using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShapePath = System.Windows.Shapes.Path;

namespace ReplyMate;

public partial class MainWindow
{
    // Creates no HWND and has no live click observation or clipboard path.
    internal MainWindow(LibraryStore library,TargetWindow synthetic,IListDraftGuard guard)
        : this(library,portableWechatText:true)
    {
        target=synthetic;
        listDraft=guard;
    }
}

internal static class DockInteractionChecks
{
    static readonly TargetWindow Personal = new((IntPtr)12,32,"Weixin","微信","微信");
    static readonly TargetWindow Enterprise = new((IntPtr)13,33,"WXWork","企业微信","企业微信");
    static readonly TargetWindow Ding = new((IntPtr)14,34,"DingTalk","钉钉","钉钉");

    static IEnumerable<T> Walk<T>(DependencyObject root)
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(root); i++) {
            var child=VisualTreeHelper.GetChild(root,i);
            if (child is T result) yield return result;
            foreach (var nested in Walk<T>(child)) yield return nested;
        }
    }
    static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    static void Render(FrameworkElement view,string path,int width=390,int height=710)
    {
        view.Measure(new Size(width,height));
        view.Arrange(new Rect(0,0,width,height));
        view.UpdateLayout();
        var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        image.Render(view);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(path); png.Save(output);
    }
    static void Click(ButtonBase control) => control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static bool Pointer(FrameworkContentElement? text,UIElement surface,RoutedEvent evt,int count=1)
    {
        var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,100,MouseButton.Left) { RoutedEvent=evt };
        if (count!=1) typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(args,count);
        if (text!=null) text.RaiseEvent(args); else surface.RaiseEvent(args);
        return args.Handled;
    }
    internal static void WeChatFrames()
    {
        // Profile measured on a 4.x main frame. No contact titles, chat text,
        // live HWNDs or targets are needed for these tests.
        const string qt="Qt51514QWindowIcon";
        const uint frame=0x96C70000, ex=0x00000100;
        static bool Main(string title,string cls=qt,uint style=frame,uint extended=ex,bool owned=false) =>
            DesktopLink.WeChatMainFrame(cls,title,style,extended,owned);
        Check(Main("微信") && Main("Weixin") && Main("WeChat (99+)","Qt670QWindowIcon") &&
            Main("微信（2）",style:frame|0x20000000) && Main("WeChat","WeChatMainWndForPC"),
            "支持语言、Qt 版本或最小化状态变化的主窗。");
        foreach (string title in new[]{"","图片查看器","图片和视频","Image Viewer","微信图片预览",
            "WeChat - Preview","微信(图片)","微信 (3).jpg","微信 (","WeChat(+)","聊天窗口"})
            Check(!Main(title),"不能将同类名和尺寸的图片、独立会话或未知窗口当作微信主窗。");
        Check(!Main("微信","ImagePreviewWnd") && !Main("WeChat","Qt51514QWindowToolSaveBits") &&
            !Main("Weixin","QtPreviewQWindowIcon") && !Main("微信",style:frame&~0x40000u) &&
            !Main("微信",extended:ex|0x80) && !Main("微信",extended:ex|0x08000000) &&
            !Main("微信",owned:true),"仅凭应用标题不应接受看图、工具、禁用激活或附属窗口。");
    }
    internal static void StickyWeChatMain()
    {
        var viewer=Personal with { Handle=(IntPtr)99 };
        static bool Keep(TargetWindow? bound,TargetWindow next,bool live=true) =>
            DesktopLink.KeepWeChatMain(bound,next.Handle,(uint)next.ProcessId,live);
        Check(Keep(Personal,viewer) && !Keep(Personal,Personal),
            "同进程的第二扇同标题窗口不能抢占已吸附主窗，切回原主窗应恢复跟随。");
        Check(!Keep(Personal,viewer,false) && !Keep(null,viewer) && !Keep(Personal,Enterprise)
            && !Keep(Personal,Ding) && !Keep(Personal,viewer with { ProcessId=60 })
            && !Keep(Enterprise,Enterprise with { Handle=(IntPtr)98 }),
            "原主窗关闭或切到别的软件／进程时不应锁死。");
    }

    internal static void Follow()
    {
        var old=JsonSerializer.Deserialize<Preferences>("{\"AutoAttach\":true,\"DirectSend\":true}")!;
        Check(DockOptions.Enabled(old,Personal) && DockOptions.Enabled(old,Enterprise) && DockOptions.Enabled(old,Ding)
            && !old.SendToWeChatSelf,"旧设置不能自行赋予外发许可。");
        Check(!DockOptions.Enabled(old,Personal with { ProcessName="Other" }),"不应接受同名窗口。");
        Check(!DockOptions.ShouldFollow(false,false,false,false,old) && DockOptions.ShouldFollow(false,true,false,false,old) &&
            !DockOptions.ShouldFollow(true,false,true,false,old) && !DockOptions.ShouldFollow(true,false,false,true,old),
            "主动隐藏、对话框或最小化不应拉起助手。");
        Check(DesktopLink.DockFlags(false,true,true,false,false)==0x213 &&
            DesktopLink.DockFlags(false,false,true,false,false)==null &&
            DesktopLink.DockFlags(false,true,true,true,false)==null &&
            DesktopLink.DockFlags(false,true,true,false,true)==null &&
            DesktopLink.DockFlags(true,false,true,false,false)==0x214 &&
            DesktopLink.DockFlags(true,true,true,false,false)==0x210,
            "仅目标聊天在前台时应无激活恢复层级，不能修改置顶。");
        for(int mask=0; mask<16; mask++)
        {
            bool Bit(int n) => (mask & n)!=0;
            old.AutoAttach=Bit(1); old.AttachWeChat=Bit(2); old.AttachWeCom=Bit(4); old.AttachDingTalk=Bit(8);
            Check(DockOptions.Enabled(old,Personal)==(Bit(1)&&Bit(2)) &&
                DockOptions.Enabled(old,Enterprise)==(Bit(1)&&Bit(4)) &&
                DockOptions.Enabled(old,Ding)==(Bit(1)&&Bit(8)),"吸附开关交叉影响。");
        }
    }

    internal static void Controls(string root)
    {
        var store=new LibraryStore(Path.Combine(root,"qa15-dock"));
        var old=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window=new MainWindow(store);
        var settings=new SettingsDialog(store,initialPage:"吸附设置");
        try
        {
            var toolbar=window.AttachToggleButton;
            Render(window.RootLayout,Path.Combine(root,"dock-off.png"));
            var off=((ShapePath)toolbar.Content).Data.ToString();
            Click(toolbar);
            Render(window.RootLayout,Path.Combine(root,"dock-on.png"));
            Check(store.Data.Settings.AutoAttach && Equals(toolbar.ToolTip,"关闭吸附") &&
                ((ShapePath)toolbar.Content).Data.ToString()!=off && window.TargetBar.Visibility==Visibility.Collapsed &&
                window.FindName("TargetLabel")==null && new LibraryStore(store.Root).Data.Settings.AutoAttach,
                "工具栏未切换、图形未变化或仍显示吸附状态。");
            var body=(FrameworkElement)settings.Content;
            Render(body,Path.Combine(root,"dock-settings.png"),520,440);
            var opts=Walk<CheckBox>(body).Where(c=>c.Content is string).ToDictionary(c=>(string)c.Content);
            var master=opts["自动跟随聊天软件"];
            master.IsChecked=true;
            opts["企业微信"].IsChecked=false;
            store.Change(d=>DockOptions.Save(d.Settings,master,opts["微信"],opts["企业微信"],opts["钉钉"]));
            var saved=new LibraryStore(store.Root).Data.Settings;
            Check(DockOptions.Enabled(saved,Personal) && !DockOptions.Enabled(saved,Enterprise) &&
                DockOptions.Enabled(saved,Ding),"三软件选择未持久化。");
            Click(toolbar);
            Check(!store.Data.Settings.AutoAttach && !store.Data.Settings.AttachWeCom &&
                Equals(toolbar.ToolTip,"开启吸附") && ((ShapePath)toolbar.Content).Data.ToString()==off,
                "关闭吸附时应保留软件选择。");
        }
        finally { settings.Close(); window.Close(); Application.Current.ShutdownMode=old; }
    }

    sealed class Draft : IListDraftGuard
    {
        public bool Focus=true;
        public readonly List<string> Received=new();
        public bool ProtectMouseActivation() => Focus;
        public bool QaListGestureAllowed() => Focus;
        public string? GestureBlock => "请点击消息输入框";
        public string? ClipboardBlock => null;
        public string AppLabel => "合成草稿";
        public bool UsedDirectInput => false;
        public Task<bool> TryFill(string text,bool fromListGesture)
        {
            Check(Focus && fromListGesture,"未验证光标或不是真实列表入口。");
            Received.Add(text); return Task.FromResult(true);
        }
    }

    internal static void Nested(string root)
    {
        var store=new LibraryStore(Path.Combine(root,"qa15-nested"));
        var parent=store.Data.Categories[0];
        var category=new Category { Name="年会相关",ParentId=parent.Id };
        const string phrase="纯合成话术🙂\r\nhttps://example.invalid/";
        var entry=store.SaveEntry(new Entry { Title="年会案例测试", CategoryId=category.Id, Parts=new(){new() { Text=phrase }} },new[]{category},null);
        var draft=new Draft();
        var old=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window=new MainWindow(store,Personal,draft);
        try
        {
            var tab=window.CategoryRail.Children.OfType<ToggleButton>().Single(t=>Equals(t.Tag,parent.Id));
            Click(tab);
            Render(window.RootLayout,Path.Combine(root,"qa15-closed.png"));
            var list=window.EntryList;
            var header=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Check(!tab.Focusable && header.Content is SpeechGroupHeader { Expanded:false },
                "不是折叠状态的二级分类。");
            Check(Pointer(null,header,Mouse.PreviewMouseDownEvent),"标题按下会抢走微信焦点。");
            Pointer(null,header,Mouse.PreviewMouseUpEvent);
            Render(window.RootLayout,Path.Combine(root,"qa15-expanded.png"));
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            Check(row.Content is Entry { IsNestedInList:true } current && current.Id==entry.Id,"二级分类未展开。");
            var run=Walk<TextBlock>(row).SelectMany(t=>t.Inlines.OfType<Run>()).First(r=>r.Text==entry.Title);
            Check(ReferenceEquals(MainWindow.RoutedRow(list,run),row),"无法从标题回溯至子话术。");
            list.SelectedIndex=0;
            void Double()
            {
                Check(Pointer(run,row,Mouse.PreviewMouseDownEvent),"首次按下未保留输入框焦点。");
                Pointer(run,row,Mouse.PreviewMouseUpEvent);
                Check(Pointer(run,row,Mouse.PreviewMouseDownEvent,2),"第二次按下未由话术处理。");
                Pointer(run,row,Mouse.PreviewMouseUpEvent,2);
            }
            Double();
            Check(draft.Received.SequenceEqual(new[] { phrase }) && list.SelectedIndex==0,
                "应按实际双击的二级话术单次填入，而不是已选行。");
            draft.Focus=false;
            Double();
            Check(draft.Received.Count==1 && window.NoticeText.Text.Contains("未发送"),"失焦时不应填入。");
        }
        finally { window.Close(); Application.Current.ShutdownMode=old; }
    }

    sealed class Helper : IFileHelperEndpoint
    {
        public FileHelperProof? State=new("synthetic","filehelper",true,Personal.Handle,Personal.ProcessId,
            "synthetic-session",1,true,true,string.Empty,0);
        public List<string> Sent=new();
        public FileHelperProof? Inspect(TargetWindow target) => State;
        public Task<bool> CommitIfUnchanged(TargetWindow target, FileHelperProof proof,string text,Func<bool> valid)
        {
            if (!valid() || proof!=State || !proof.Valid(target)) return Task.FromResult(false);
            Sent.Add(text);
            State=State with { Revision=State.Revision+1 };
            return Task.FromResult(true);
        }
    }

    internal static void SelfArrow(string root)
    {
        var store=new LibraryStore(Path.Combine(root,"qa15-self"));
        store.Change(d=>{ d.Settings.AutoAttach=true; d.Settings.DirectSend=true; });
        var helper=new Helper();
        var gesture=new QuickSendGesture(()=>Personal,()=>store.Data,_=>false,()=>200,helper);
        var old=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window=new MainWindow(store,gesture);
        try
        {
            Render(window.RootLayout,Path.Combine(root,"qa15-arrow.png"));
            var list=window.EntryList; list.SelectedIndex=0;
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            var arrow=Walk<Border>(row).Single(b=>b.Name=="QuickSendArrow");
            var entry=(Entry)row.Content;
            void Down()=>Pointer(null,arrow,Mouse.PreviewMouseDownEvent);
            void Up()=>Pointer(null,arrow,Mouse.PreviewMouseUpEvent);
            Down(); Up();
            Check(helper.Sent.Count==0 && window.NoticeText.Text.Contains("未开启"),"本地开关不应授权外发。");
            store.Data.Settings.SendToWeChatSelf=true;
            var unavailable=new QuickSendGesture(()=>Personal,()=>store.Data,_=>false,()=>200);
            Check(unavailable.Begin(arrow,entry,1)==FileHelperGuard.Unavailable,"无独立身份渠道不应发送。");
            var initial=helper.State!;
            foreach (var unsafePeer in new FileHelperProof?[]{ null, initial with { Account="" },initial with { Peer="customer" },
                initial with { IsOfficialSelfHelper=false },initial with { PendingAttachments=null },initial with { PendingAttachments=1 },
                initial with { CompleteDraft=null }, initial with { CompleteDraft=" " },initial with { IsForeground=false },
                initial with { ComposerFocused=false },initial with { Window=(IntPtr)123 },initial with { ProcessId=541 },
                initial with { Session="" } })
            {
                helper.State=unsafePeer; Down(); Up();
                helper.State=initial; Down(); helper.State=unsafePeer; Up();
                Check(helper.Sent.Count==0,"收件人、草稿或附件不可核验时未阻断。");
            }
            helper.State=initial; Down(); helper.State=initial with { Revision=2 }; Up();
            Check(helper.Sent.Count==0,"外部输入变化后清空仍不应发送。");
            Down(); Up(); Up();
            Check(helper.Sent.SequenceEqual(new[] { entry.PlainText }) && list.SelectedIndex==0 &&
                window.NoticeText.Text.Contains("微信文件传输助手"),"合成身份验证通过后应仅发送所点行一次。");
        }
        finally { window.Close(); Application.Current.ShutdownMode=old; }
    }
}
