using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace ReplyMate;

// Real routed WPF list events without an HWND, real clipboard or any external input.
internal static class DraftFocusChecks
{
    static readonly TargetWindow Chat=new((IntPtr)41,214,"Weixin","微信","微信");
    static void Check(bool pass,string cause)
    {
        if (!pass) throw new InvalidOperationException(cause);
    }
    sealed class DelayedDraft : IListDraftGuard
    {
        internal bool Focus;
        public long GestureEpoch { get; set; }
        internal int Checked;
        internal readonly List<string> Inputs=new();
        internal readonly TaskCompletionSource<bool> Finish=new();
        public bool ProtectMouseActivation() => Focus;
        public bool QaListGestureAllowed() { Checked++; return Focus; }
        public string? GestureBlock { get; set; }="未见光标";
        public string? ClipboardBlock => null;
        public string AppLabel => "微信";
        public bool UsedDirectInput => false;
        public Task<bool> TryFill(string text,bool fromListGesture)
        {
            Check(Focus && fromListGesture,"未确认焦点或不是双击。");
            Inputs.Add(text);
            return Finish.Task;
        }
    }
    static Border FindZone(ListBoxItem row)
    {
        static Border? Walk(DependencyObject current)
        {
            if (current is Border { Name: "EntryFillZone" } zone) return zone;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(current); i++)
                if (Walk(System.Windows.Media.VisualTreeHelper.GetChild(current,i)) is { } found) return found;
            return null;
        }
        return Walk(row) ?? throw new InvalidOperationException("Missing entry fill zone");
    }

    internal static void Down(ListBoxItem row,int count,int timestamp=100)
    {
        var e=new MouseButtonEventArgs(Mouse.PrimaryDevice,timestamp,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent};
        typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(e,count);
        FindZone(row).RaiseEvent(e);
        Check(e.Handled,"双击不应将焦点转给列表。");
        FindZone(row).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,timestamp+1,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseUpEvent});
    }

    internal static void Activation(bool positive)
    {
        var panel=(IntPtr)17;
        var third=(IntPtr)91;
        var box=new DesktopLink.Rect{Left=12,Top=5,Right=790,Bottom=917};
        var point=new WeChatDraftQa.Point{X=420,Y=705};
        var press=new WeChatDraftQa.ActivationPress(Chat,box,point,100);
        var moved=box; moved.Left++;
        var drift=point; drift.X+=4;
        var outside=point; outside.Y=110;
        var title=new byte[]{12,13,14};
        if (positive)
        {
            Check(press.Observe(Chat,box,point,Chat.Handle,panel,panel,true,100)==false &&
                press.Observe(Chat,box,point,Chat.Handle,panel,panel,true,143)==false &&
                press.Observe(Chat,box,point,Chat.Handle,panel,Chat.Handle,true,178)==true,
                "侧栏先收到按下，78ms 后同一输入框仍按住才可重新取证。");
            var click=new WeChatDraftQa.ComposerPress(Chat,box,title,press.At);
            Check(click.Confirm(Chat,box,title,400,true,false,true)==true &&
                  click.Confirm(Chat,box,title,950,true,false,false)==false &&
                  click.Confirm(Chat,box,title,951,true,false,true)==null,
                  "按原按下时刻计时，激活不得重新开始 850ms 窗口。");
            return;
        }
        Check(press.Observe(Chat,box,point,Chat.Handle,panel,panel,false,100)==null &&
            press.Observe(Chat,box,point,Chat.Handle,panel,Chat.Handle,false,145)==null &&
            press.Observe(Chat,box,point,Chat.Handle,panel,Chat.Handle,true,201)==null &&
            press.Observe(Chat,box,point,Chat.Handle,panel,Chat.Handle,true,99)==null &&
            press.Observe(Chat,box,point,Chat.Handle,panel,third,true,180)==null &&
            press.Observe(Chat,box,point,Chat.Handle,panel,IntPtr.Zero,true,180)==null &&
            press.Observe(Chat,box,point,third,panel,Chat.Handle,true,180)==null &&
            press.Observe(Chat,box,point,IntPtr.Zero,panel,Chat.Handle,true,180)==null &&
            press.Observe(Chat,moved,point,Chat.Handle,panel,Chat.Handle,true,180)==null &&
            press.Observe(Chat,box,drift,Chat.Handle,panel,Chat.Handle,true,180)==null &&
            press.Observe(Chat with {},box,point,Chat.Handle,panel,Chat.Handle,true,180)==null &&
            (press with { AtPoint=outside }).Observe(Chat,box,outside,Chat.Handle,panel,panel,true,100)==null,
            "无按下、松开、超时、切窗、遮挡、拖动、重绑及非输入区域必须拒绝。");
    }

    internal static void SameTickSidebarHandoff()
    {
        var sidebar=(nint)17;
        var chat=Chat.Handle;
        var other=(nint)91;
        const long witness=15157;
        // Native trace: the side panel became foreground *between* checks,
        // age=78ms. Its timestamp remains 15157, even after parking.
        bool ParkAtFailure(nint before,nint failed,nint after,long now,bool geometry=true,
            bool binding=true,bool visible=true,long evidence=witness) =>
            WeChatQaSamples.CanParkFreshProofOnOwnSidebar(before,failed,after,chat,sidebar,geometry,binding,visible,evidence,now);
        bool Park(nint before,nint after,long now,bool binding=true,bool visible=true,long evidence=witness) =>
            ParkAtFailure(before,sidebar,after,now,binding:binding,visible:visible,evidence:evidence);
        Check(Park(chat,sidebar,15235) && Park(chat,sidebar,witness+1000),"合法交接应与秒内的侧栏初次采样一致。");
        Check(!Park(chat,sidebar,witness+1001) && !Park(chat,sidebar,15235,evidence:-1) &&
            !Park(chat,sidebar,witness-1), "不能因交接刷新或倒拨光标凭证。");
        Check(!Park(chat,other,15235) && !Park(chat,0,15235) && !Park(chat,chat,15235) &&
            !Park(other,sidebar,15235) && !Park(sidebar,sidebar,15235) &&
            !Park(chat,sidebar,15235,binding:false) && !Park(chat,sidebar,15235,visible:false),
            "只保留同一微信窗口变为本侧栏的有时限凭证，不保留换窗、侧栏不可见或解绑。");
        Check(!ParkAtFailure(chat,other,sidebar,15235) && !ParkAtFailure(chat,0,sidebar,15235) &&
            !ParkAtFailure(chat,sidebar,sidebar,15235,geometry:false) &&
            !ParkAtFailure(chat,sidebar,other,15235), "失败的那次取样不是本侧栏、或几何已变时，后续回本侧栏也不得修复旧证据。");
        // Parking did not invoke anything. On real explicit double-click the
        // existing ReturnFromSidebar still requires verified target focus,
        // rather than treating a valid lease as a write or send grant.
        foreach (var next in new[]{chat,other})
        {
            var active=sidebar;
            int requests=0;
            bool regained=WeChatDraftQa.ReturnFromSidebar(sidebar,chat,()=>Park(chat,sidebar,15235),
                ()=>active,hwnd=>{Check(hwnd==chat,"不得请求其它窗口。");active=next;requests++;return true;},
                _=>throw new InvalidOperationException("不能添加一次回窗重试。")).GetAwaiter().GetResult();
            Check(regained==(next==chat) && requests==1,"回到其它窗口时即使原凭证没到期也必须拒绝。");
        }
    }

    internal static void TimedProof()
    {
        var box=new DesktopLink.Rect { Left=12,Top=5,Right=790,Bottom=917 };
        var title=new byte[]{41,55,70};
        var click=new WeChatDraftQa.ComposerPress(Chat,box,title,120);
        var other=Chat with { Handle=(IntPtr)42,ProcessId=215 };
        var moved=box; moved.Top++;
        Check(click.Confirm(Chat,box,title,270,true,false,false)==false &&
              click.Confirm(Chat,box,title.ToArray(),935,true,false,true)==true,
              "已观察的点击在光标闪烁期间被误取消。");
        Check(click.Confirm(Chat,box,title,971,true,false,true)==null &&
              click.Confirm(Chat,box,title,119,true,false,true)==null &&
              click.Confirm(Chat,moved,title,405,true,false,true)==null &&
              click.Confirm(other,box,title,405,true,false,true)==null &&
              click.Confirm(Chat with {},box,title,405,true,false,true)==null &&
              click.Confirm(Chat,box,new byte[]{41,55,71},405,true,false,true)==null &&
              click.Confirm(Chat,box,null,405,true,false,true)==null &&
              click.Confirm(Chat,box,title,405,false,false,true)==null &&
              click.Confirm(Chat,box,title,405,true,true,true)==null,
              "过期、切窗、变位、变更标题、搜索或失焦后不应保留授权。");
    }

    internal static void ChangedChat()
    {
        foreach (int frameWidth in new[]{650,778,792,806,1120,1450}) ChangedChat(frameWidth);
    }

    static void ChangedChat(int frameWidth)
    {
        using var frame=new System.Drawing.Bitmap(WeChatDraftHeader.Width(frameWidth),WeChatDraftHeader.Height);
        var title=new System.Drawing.Rectangle(WeChatDraftHeader.TitleX-WeChatDraftHeader.X,
            WeChatDraftHeader.TitleY-WeChatDraftHeader.Y,WeChatDraftHeader.TitleWidth(frameWidth),WeChatDraftHeader.TitleHeight);
        Check(title.Width>128 && WeChatDraftHeader.X+title.Right==frameWidth-WeChatDraftHeader.Toolbar,
            "长标题未按窗口宽度核对或覆盖了工具栏");
        var search=new System.Drawing.Rectangle(0,0,WeChatDraftHeader.SearchWidth,WeChatDraftHeader.Height);
        byte[]? Standalone()
        {
            using var image=frame.Clone(title,frame.PixelFormat);
            return WeChatDraftHeader.TitleOnly(image);
        }
        byte[] first=Standalone()!;
        Check(WeChatDraftHeader.Read(frame)!.Failure(first)==null,"同一会话标题读取不一致");
        // Changing either end of the title must revoke the old witness,
        // including when switching back to the first conversation.
        foreach (int x in new[]{title.Left,title.Left+128,title.Right-1})
        {
            frame.SetPixel(x,title.Top,System.Drawing.Color.Black);
            var second=Standalone()!;
            var snapshot=WeChatDraftHeader.Read(frame)!;
            Check(snapshot.Failure(first)==DraftEvent.RecheckTitle && snapshot.Failure(second)==null &&
                snapshot.Failure(null)==DraftEvent.RecheckTitle,"切到新会话后沿用了旧标题");
            frame.SetPixel(x,title.Top,System.Drawing.Color.FromArgb(0));
            var after=WeChatDraftHeader.Read(frame)!;
            Check(after.Failure(second)==DraftEvent.RecheckTitle && after.Failure(first)==null,"切回未拒绝过期凭据");
        }
        for(int x=0;x<131;x++) frame.SetPixel(x,0,System.Drawing.Color.Green);
        Check(WeChatDraftHeader.Read(frame)!.Failure(first)==null,"搜索阈值下误判");
        frame.SetPixel(131,0,System.Drawing.Color.Green);
        using var band=frame.Clone(search,frame.PixelFormat);
        Check(WeChatDraftHeader.Read(frame)!.Failure(first)==DraftEvent.RecheckSearch &&
            WeChatDraftHeader.SearchOnly(band) && WeChatDraftHeader.Read(band)==null &&
            WeChatDraftHeader.SearchOnly(frame),"活动搜索或不明窗口未被阻断");
    }

    internal static void BlinkHandoff()
    {
        var panel=(IntPtr)11;
        var box=new DesktopLink.Rect { Left=12,Top=5,Right=804,Bottom=949 };
        var title=new byte[]{7,11,2};
        var click=new WeChatDraftQa.ComposerPress(Chat,box,title,39750);
        Check(click.Confirm(Chat,box,title,39922,true,false,false)==false &&
            click.Confirm(Chat,box,title,40078,false,false,true,true)==false &&
            click.Confirm(Chat,box,title,40235,false,false,false,true)==false,
            "切到本侧栏可保持待复核，不能沿用切前看见的光标");
        Check(click.Confirm(Chat,box,title,40078,false,true,false,true)==null &&
            click.Confirm(Chat,box,new byte[]{7,11,3},40078,false,false,false,true)==null &&
            click.Confirm(Chat,box,title,40601,false,false,true,true)==null &&
            click.Confirm(Chat,box,title,40078,false,false,true)==null &&
            click.Confirm(Chat with {},box,title,40078,false,false,true,true)==null,
            "换窗、换标题、搜索、过期均应撤销");
        var active=panel;
        int requests=0,reads=0;
        long now=40235;
        var ok=click.RecheckFromSidebar(panel,()=>true,()=>active,hwnd=>{
            requests++; active=hwnd; return true;
        },()=>now,()=>click.Confirm(Chat,box,title,now,active==Chat.Handle,false,++reads==3),
            ms=>{now+=ms;return Task.CompletedTask;}).GetAwaiter().GetResult();
        Check(ok && requests==1 && reads==3 && now==40285,"双击后必须返回原会话重新看见光标");
    }

    internal static void ReopenedIdleQtGesture()
    {
        const nint owner=50,panel=71,list=51,editor=52,unrelatedChild=53;
        const uint thread=17,pid=29;
        var chat=new TargetWindow(owner,(int)pid,"Weixin","微信","微信");
        var title=new byte[]{3,2,1};
        var bounds=new DesktopLink.Rect{Left=22,Top=19,Right=890,Bottom=810};
        // The two clicks belong to one normal-sized, currently foreground
        // main window. No real applications, clipboard, hooks or input.
        var clicks=new WeChatQaGesture();
        Check(!clicks.Observe("A",1) && clicks.Observe("A",2) && !clicks.Observe("A",2),
            "只允许同一条话术的第一个完整双击，且不重播第二击。");
        foreach (nint original in new[]{(nint)0,list,owner})
        {
            var click=new WeChatDraftQa.ComposerPress(chat,bounds,title,250,original,WideCaret:true,ExplicitForegroundPair:true);
            var cold=new WeChatDraftQa.EditorOwnerProbe(original==0 ? WeChatDraftQa.EditorOwnerProbeKind.Unfocused :
                WeChatDraftQa.EditorOwnerProbeKind.Read,owner,original);
            Check(cold.CanInspectIdle && !new WeChatDraftQa.EditorOwnerProbe(WeChatDraftQa.EditorOwnerProbeKind.NoGuiInfo,panel,0).CanInspectIdle &&
                !new WeChatDraftQa.EditorOwnerProbe(WeChatDraftQa.EditorOwnerProbeKind.DifferentNativeControl,owner,0).CanInspectIdle,
                "只有已核对的主窗无焦点（或其已有子窗）可尝试读取空框，未知/菜单/其他窗口不能。");
            Check(click.Confirm(chat,bounds,title,280,true,false,false,editor:original)==false,
                "初始没有光标，不能把原列表焦点当填入许可。");
            var attempt=new WeChatDraftQa.IdleFocusAttempt(true);
            Check(attempt.TryInspect(),"完整双击未得到首次只读观察机会。");
            attempt.Complete(WeChatDraftQa.IdleFocusResult.NotReady);
            Check(attempt.TryInspect(),"暂未找到空框且没发送聚焦操作，应能在原期限内再观察。");
            Check(WeChatDraftQa.OwnedIdleDestination(editor,owner,owner,thread,thread,pid,pid) &&
                !WeChatDraftQa.OwnedIdleDestination(editor,panel,owner,thread,thread,pid,pid) &&
                !WeChatDraftQa.OwnedIdleDestination(editor,owner,owner,thread+1,thread,pid,pid) &&
                !WeChatDraftQa.OwnedIdleDestination(editor,owner,owner,thread,thread,pid+1,pid),
                "只允许命中同主窗、同进程和同GUI线程的实测空编辑区。");
            if(original!=0)
                Check(click.Confirm(chat,bounds,title,320,true,false,true,editor:editor)==null,
                    "旧核验即使在同一主窗也会拒绝子控件变化，不能无条件放宽。");
            var returned=new WeChatDraftQa.EditorOwnerProbe(WeChatDraftQa.EditorOwnerProbeKind.Read,owner,editor);
            var receipt=WeChatDraftQa.IdleFocusReceipt.Complete(click,editor,cold,returned,true,true,true) ??
                throw new InvalidOperationException("安全目标从当前主窗同线程返回有效焦点，应该可登记。");
            Check(
                WeChatDraftQa.IdleFocusReceipt.Complete(click,editor,cold,returned,false,true,true)==null &&
                WeChatDraftQa.IdleFocusReceipt.Complete(click,editor,cold,returned,true,false,true)==null &&
                WeChatDraftQa.IdleFocusReceipt.Complete(click,editor,cold,returned,true,true,false)==null &&
                WeChatDraftQa.IdleFocusReceipt.Complete(click,editor,cold,returned with {Editor=unrelatedChild},true,true,true)==null,
                "仅在本次成对按下/松开均返回成功、会话仍相同且新焦点来自命中控件时登记回执。");
            attempt.Complete(WeChatDraftQa.IdleFocusResult.Requested);
            Check(!attempt.TryInspect() && receipt.For(click with {})==0 && receipt.For(click)==editor,
                "聚焦最多尝试一次，许可不能被下一次双击借走。");
            Check(click.Confirm(chat,bounds,title,320,true,false,false,editor:editor,requestedEditor:receipt.For(click))==false &&
                click.Confirm(chat,bounds,title,320,true,false,true,editor:editor,requestedEditor:receipt.For(click))==true,
                "别名只有在本次点击的控件上再次看见光标后才可填入。");
            Check(click.Confirm(chat,bounds,title,320,true,false,true,editor:unrelatedChild,requestedEditor:receipt.For(click))==null,
                "发出聚焦请求后，未命中的同进程子控件不能替代已明确授权的这次焦点。");
            Check(click.Confirm(chat,bounds,[3,2,2],320,true,false,true,editor:editor,requestedEditor:receipt.For(click))==null &&
                click.Confirm(chat with {Handle=owner+1},bounds,title,320,true,false,true,editor:editor,requestedEditor:receipt.For(click))==null &&
                click.Confirm(chat,bounds,title,320,false,false,true,editor:editor,requestedEditor:receipt.For(click))==null &&
                click.Confirm(chat,bounds,title,320,true,true,true,editor:editor,requestedEditor:receipt.For(click))==null &&
                click.Confirm(chat,bounds,title,1101,true,false,true,editor:editor,requestedEditor:receipt.For(click))==null,
                "换会话/窗口、搜索、失去前台或超时均不得复用聚焦凭据。");
        }
        var capped=new WeChatDraftQa.IdleFocusAttempt(true);
        for(int i=0;i<3;i++){Check(capped.TryInspect(),"只读采样次数意外减少。");capped.Complete(WeChatDraftQa.IdleFocusResult.NotReady);}
        Check(!capped.TryInspect() && !new WeChatDraftQa.IdleFocusAttempt(false).TryInspect(),"禁止无限观察或无手势尝试。");
        var denied=new WeChatDraftQa.IdleFocusAttempt(true);
        Check(denied.TryInspect(),"无首次机会。");
        denied.Complete(WeChatDraftQa.IdleFocusResult.Denied);
        Check(!denied.TryInspect(),"安全条件失败之后应立即停止。");
    }

    internal static void ArrowPanelReproof()
    {
        foreach (int shift in new[]{0,53})
        {
            const int width=1085;
            int headerWidth=WeChatDraftHeader.Width(width,shift);
            using var active=new System.Drawing.Bitmap(headerWidth,WeChatDraftHeader.Height);
            using var inactive=new System.Drawing.Bitmap(headerWidth,WeChatDraftHeader.Height);
            int left=WeChatDraftHeader.TitleX+shift-WeChatDraftHeader.X,top=WeChatDraftHeader.TitleY-WeChatDraftHeader.Y;
            void Draw(System.Drawing.Bitmap frame,int neutral)
            {
                using var g=System.Drawing.Graphics.FromImage(frame);
                g.Clear(System.Drawing.Color.FromArgb(neutral,neutral,neutral));
                using var ink=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(35,35,35));
                for (int x=left+7;x<left+75;x+=6) g.FillRectangle(ink,x,top+3,3,11);
            }
            Draw(active,250); Draw(inactive,250);
            // The editor's gray edge can disappear on a panel repaint even
            // though the still-owned title is fully visible and unchanged.
            int observations=0;
            WeChatComposerLayout.Profile layout=new(105,shift);
            var recorded=WeChatDraftQa.PanelGestureLayout(null,()=>{observations++;return layout;});
            var retained=WeChatDraftQa.PanelGestureLayout(recorded,()=>{observations++;return null;});
            Check(recorded==layout && retained==layout && observations==1,
                "抬起时不应用非前台输入框的重绘结果替换本次实测几何。");
            var pressed=WeChatDraftHeader.ReadVisibleTitle(active,shift);
            var released=WeChatDraftHeader.ReadVisibleTitle(inactive,shift);
            Check(pressed!=null && released!=null &&
                WeChatDraftHeader.GestureFailure(released,pressed.Title,true)==null,
                "前台切到自己的侧栏时，仍需读取同一个当前可见标题。");
            int sends=0;
            var action=new WeChatArrowTrial.Pending(()=>WeChatDraftHeader.GestureFailure(released,pressed!.Title,true)==null,
                ()=>{sends++; return WeChatArrowOutcome.Requested;});
            bool focused=false;
            var awaiting=new WeChatDraftQa.ComposerPress(Chat,new(),pressed!.Title,51,9,WideCaret:true,ExplicitForegroundPair:true);
            Check(awaiting.Confirm(Chat,new(),released!.Title,181,true,false,focused,editor:9)==false && sends==0,
                "侧栏看到的标题仅允许重验，不等于已找到了编辑框。");
            focused=true;
            Check(awaiting.Confirm(Chat,new(),released.Title,181,true,false,focused,editor:9)==true,
                "回到原会话且看到实时光标后才允许预填。");
            action.PrefillAccepted();
            Check(action.Finish(true,()=>focused)==WeChatArrowOutcome.Requested &&
                action.Finish(true,()=>true)==WeChatArrowOutcome.NoPrefill && sends==1,
                "同名同框一次原生请求，不因重验证重复发送。");
            // Change real title ink at the very end. Do not mask the changed
            // title just because the short prefix or overall background agrees.
            inactive.SetPixel(headerWidth-2,top+10,System.Drawing.Color.Black);
            var changed=WeChatDraftHeader.ReadVisibleTitle(inactive,shift);
            Check(WeChatDraftHeader.GestureFailure(changed,pressed.Title,true)?.Contains("会话已切换")==true,
                "同前缀但末尾改变，必须撤销当前操作。");
            Check(WeChatDraftHeader.GestureFailure(null,pressed.Title,true)?.Contains("未能确认微信会话标题")==true &&
                WeChatDraftHeader.GestureFailure(released,pressed.Title,false)?.Contains("焦点已变化")==true,
                "界面不可见、标题空或第三方接管焦点时，拒绝但不冒称切换会话。");
            for(int x=0;x<132;x++) inactive.SetPixel(x,0,System.Drawing.Color.Green);
            Check(WeChatDraftHeader.GestureFailure(WeChatDraftHeader.ReadVisibleTitle(inactive,shift),pressed.Title,true)
                ?.Contains("搜索")==true,"激活搜索不能通过正常发消息的验收。");
        }
    }

    internal static void FirstConversationIsNotSearch()
    {
        const int frameWidth=778;
        int width=WeChatDraftHeader.Width(frameWidth);
        // Match the old, over-tall header capture. After a native Send the
        // selected chat moves to y=88 and contributes >132 green pixels there.
        using var screen=new System.Drawing.Bitmap(width,58);
        for (int y=88-WeChatDraftHeader.Y;y<screen.Height;y++)
            for (int x=0;x<181;x++) screen.SetPixel(x,y,System.Drawing.Color.FromArgb(7,193,96));
        var headerRect=new System.Drawing.Rectangle(0,0,width,WeChatDraftHeader.Height);
        var searchRect=new System.Drawing.Rectangle(0,0,WeChatDraftHeader.SearchWidth,WeChatDraftHeader.Height);
        using var header=screen.Clone(headerRect,screen.PixelFormat);
        using var search=screen.Clone(searchRect,screen.PixelFormat);
        var ready=WeChatDraftHeader.Read(header) ?? throw new InvalidOperationException("未读取微信页头。");
        Check(88-WeChatDraftHeader.Y<screen.Height && WeChatDraftHeader.SearchBottom<=82 &&
            WeChatDraftHeader.TitleY+WeChatDraftHeader.TitleHeight<=WeChatDraftHeader.SearchBottom &&
            !ready.SearchActive && !WeChatDraftHeader.SearchOnly(search),
            "位于第一行的选中会话不能被误判成搜索。");

        // A genuine search indication inside the strip still fails closed,
        // including near its lower edge and with an unchanged title.
        int inside=WeChatDraftHeader.Height-1;
        for (int x=0;x<132;x++) screen.SetPixel(x,inside,System.Drawing.Color.FromArgb(7,193,96));
        using var active=screen.Clone(headerRect,screen.PixelFormat);
        using var activeSearch=screen.Clone(searchRect,screen.PixelFormat);
        Check(WeChatDraftHeader.Read(active)!.Failure(ready.Title)==DraftEvent.RecheckSearch &&
            WeChatDraftHeader.SearchOnly(activeSearch),"真正的搜索提示没有阻断填入。");
    }

    internal static void MovedComposerSeam()
    {
        static System.Drawing.Color Gray(int tone)=>System.Drawing.Color.FromArgb(tone,tone,tone);
        foreach(var (width,height,left,top) in new[]{(792,944,317,695),(1085,800,369,486),(1180,930,428,633)})
        {
            using var window=new System.Drawing.Bitmap(width,height);
            int right=width-16,bottom=height-(left==369?13:16);
            using(var g=System.Drawing.Graphics.FromImage(window))
            {
                g.Clear(Gray(250));
                using var list=new System.Drawing.SolidBrush(Gray(238));
                using var border=new System.Drawing.Pen(Gray(226));
                using var hint=new System.Drawing.SolidBrush(Gray(202));
                using var inactive=new System.Drawing.SolidBrush(Gray(237));
                using var label=new System.Drawing.SolidBrush(Gray(160));
                g.FillRectangle(list,0,0,left-9,height);
                g.DrawRectangle(border,left,top,right-left,bottom-top);
                for(int x=left+15;x<left+147;x+=4) g.FillRectangle(hint,x,top+15,1,16);
                // Taller disabled button: old bottom-22 probe's background
                // sample hits the button itself; the target must still be idle.
                g.FillRectangle(inactive,right-63,bottom-(left==369?44:37),52,left==369?37:30);
                for(int x=right-49;x<right-23;x+=3) g.FillRectangle(label,x,bottom-(left==369?32:28),1,12);
                using var title=new System.Drawing.SolidBrush(Gray(90)); g.FillRectangle(title,left+12,49,85,12);
            }
            var probe=WeChatComposerLayout.LiveProbe(width,height);
            WeChatComposerLayout.Profile? Sample(System.Drawing.Bitmap input) =>
                WeChatComposerLayout.Measure(probe,(x,y)=>input.GetPixel(probe.Left+x,probe.Top+y).ToArgb());
            var measured=Sample(window);
            Check(measured!=null && measured.Value.Shift==left-316 && measured.Value.Offset==top+5-590,
                "横边、竖边应找出同一输入框的移动量。");
            var profile=measured!.Value;
            var idle=WeChatIdleComposer.Probe(width,height,590+profile.Offset,profile.Shift);
            using var idlePixels=window.Clone(idle,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            Check(WeChatIdleComposer.Locate(idlePixels) is {} p && p.X+idle.Left>left+80 &&
                p.X+idle.Left<right-80 && p.Y+idle.Top>top+30 && p.Y+idle.Top<bottom-45,
                "按当前输入框的边缘才可请求聚焦，不能点到会话列表或发送键。");
            if(left>=369)
            {
                using var old=window.Clone(WeChatIdleComposer.Probe(width,height,590+profile.Offset),
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                Check(WeChatIdleComposer.Locate(old)==null,"同图以旧边栏坐标必须复现定位失败。");
            }
            var frame=new System.Drawing.Rectangle(WeChatDraftHeader.X,WeChatDraftHeader.Y,
                WeChatDraftHeader.Width(width,profile.Shift),WeChatDraftHeader.Height);
            using var first=window.Clone(frame,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var header=WeChatDraftHeader.ReadVisibleTitle(first,profile.Shift);
            Check(header is {SearchActive:false} &&
                WeChatDraftHeader.Read(first,profile.Shift)?.Failure(header.Title)==null,
                "移动后标题必须按同一坐标重新取样。");
            using(var g=System.Drawing.Graphics.FromImage(window))
            using(var ink=new System.Drawing.SolidBrush(Gray(155))) g.FillRectangle(ink,left+24,49,17,12);
            using var second=window.Clone(frame,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var changed=WeChatDraftHeader.Read(second,profile.Shift);
            var bounds=new DesktopLink.Rect {Left=0,Top=0,Right=width,Bottom=height};
            var press=new WeChatDraftQa.ComposerPress(Chat,bounds,header!.Title,100,9,WideCaret:true,ExplicitForegroundPair:true);
            Check(press.Confirm(Chat,bounds,header.Title,200,true,false,false,editor:9)==false &&
                press.Confirm(Chat,bounds,header.Title,200,true,false,true,editor:9)==true &&
                press.Confirm(Chat,bounds,changed?.Title,200,true,false,true,editor:9)==null &&
                press.Confirm(Chat,bounds,header.Title,200,true,false,true,editor:14)==null,
                "聚焦只是一项请求，须同标题/所有者的新鲜光标，切聊和其他窗口必须拒绝。");
            var tail=ArrowTextCue.Area(width,height,590+profile.Offset,profile.Shift);
            Check(!tail.IsEmpty && tail.Left>=left-3 && tail.Left<left+15 && width-tail.Right>=24,
                "箭头的候选发送区必须跟随移动后的同一输入框。");
            if(left>=369)
            {
                using(var g=System.Drawing.Graphics.FromImage(window))
                using(var white=new System.Drawing.SolidBrush(Gray(250)))
                using(var caret=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(7,193,96)))
                {
                    // A green caret-shaped element in the session list is
                    // not a witness. Keep only the shifted native editor.
                    g.FillRectangle(white,left-32,tail.Y+40,15,25);
                    g.FillRectangle(caret,left-30,tail.Y+40,1,18);
                }
                using var foreign=window.Clone(tail,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                Check(!WeChatMixedCaret.HasTextTailCaret(foreign),"列表色块不能把聊天编辑框标为已激活。");
                using(var g=System.Drawing.Graphics.FromImage(window))
                using(var caret=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(7,193,96)))
                    g.FillRectangle(caret,left+25,tail.Y+50,1,18);
                using var inside=window.Clone(tail,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                Check(WeChatMixedCaret.HasTextTailCaret(inside),"实际编辑框的新光标未通过。");
            }
            int calls=0;
            bool current=true;
            var submit=new WeChatArrowTrial.Pending(()=>current,()=>{calls++;return WeChatArrowOutcome.Requested;});
            Check(submit.Finish(true,()=>true)==WeChatArrowOutcome.NoPrefill && calls==0,
                "没有本次预填不能直接发送。");
            submit=new(()=>current,()=>{calls++;return WeChatArrowOutcome.Requested;});
            submit.PrefillAccepted(); current=false;
            Check(submit.Finish(true,()=>true)==WeChatArrowOutcome.DraftOnly && calls==0,
                "布局确认后发生切聊仍不应触发发送。");
            submit=new(()=>true,()=>{calls++;return WeChatArrowOutcome.Requested;});
            submit.PrefillAccepted();
            Check(submit.Finish(true,()=>true)==WeChatArrowOutcome.Requested &&
                submit.Finish(true,()=>true)==WeChatArrowOutcome.NoPrefill && calls==1,
                "同编辑框内单箭头只触发一次。");
            using(var g=System.Drawing.Graphics.FromImage(window))
            using(var paint=new System.Drawing.SolidBrush(Gray(250))) g.FillRectangle(paint,left,top+4,4,72);
            Check(Sample(window)==null,"不能把单条横线或图片当成输入框边缘。");
        }
    }

    internal static void IdleComposer(bool positive)
    {
        // Synthetic light-theme region only. No calls into a real desktop,
        // no message sending and no screenshots or user strings in fixtures.
        foreach (var (width,height,band) in new[] {(650,760,612),(792,944,699),(965,959,733),(1450,1150,842)})
        {
            var area=WeChatIdleComposer.Probe(width,height,band);
            Check(!area.IsEmpty && area.Top<band && area.Bottom<height,"编辑器检查区越界。");
            int left=11,right=area.Width-10,top=width==792?13:19,bottom=area.Height-10;
            using var bmp=new System.Drawing.Bitmap(area.Width,area.Height);
            static System.Drawing.Color Gray(int g)=>System.Drawing.Color.FromArgb(g,g,g);
            using (var g=System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(Gray(250));
                using var border=new System.Drawing.Pen(Gray(231));
                using var hint=new System.Drawing.SolidBrush(Gray(202));
                using var inactive=new System.Drawing.SolidBrush(Gray(237));
                using var label=new System.Drawing.SolidBrush(Gray(165));
                g.DrawRectangle(border,left,top,right-left,bottom-top);
                for (int x=left+15;x<left+147;x+=4) g.FillRectangle(hint,x,top+15,1,16);
                g.FillRectangle(inactive,right-63,bottom-37,52,30);
                for (int x=right-49;x<right-23;x+=3) g.FillRectangle(label,x,bottom-28,1,12);
            }
            if (positive)
            {
                var pt=WeChatIdleComposer.Locate(bmp);
                Check(pt is {} found && found.X>left+80 && found.X<right-80 &&
                    found.Y>top+28 && found.Y<bottom-45 && bmp.GetPixel(found.X,found.Y).ToArgb()==Gray(250).ToArgb(),
                    "普通窗口、窄窗或尺寸改变时未定位到空白输入区。");
                continue;
            }
            void Deny(int x,int y,int dx,int dy,System.Drawing.Color color,string label)
            {
                using var changed=(System.Drawing.Bitmap)bmp.Clone();
                using (var g=System.Drawing.Graphics.FromImage(changed))
                using (var brush=new System.Drawing.SolidBrush(color)) g.FillRectangle(brush,x,y,dx,dy);
                Check(WeChatIdleComposer.Locate(changed)==null,"不应向这种区域请求聚焦："+label);
            }
            Deny(left,top,right-left+1,2,Gray(250),"没有编辑器边界");
            Deny(left,top+7,right-left,1,Gray(226),"多条边界");
            using (var noHint=(System.Drawing.Bitmap)bmp.Clone())
            {
                using (var g=System.Drawing.Graphics.FromImage(noHint))
                using (var paper=new System.Drawing.SolidBrush(Gray(250)))
                    g.FillRectangle(paper,left+10,top+10,154,28);
                Check(WeChatIdleComposer.Locate(noHint)!=null,"禁用发送且空编辑区无需出现占位提示。");
            }
            Deny(left+14,top+12,1,20,System.Drawing.Color.FromArgb(7,193,96),"已有光标");
            Deny(left+14,top+12,12,15,Gray(31),"已有文字");
            Deny(right-51,top+9,30,30,System.Drawing.Color.Pink,"已放图片");
            Deny(right-63,bottom-37,52,30,System.Drawing.Color.Green,"发送键可用");
            Deny(right-63,bottom-37,52,30,Gray(237),"没有发送键");
        }
        Check(WeChatIdleComposer.Probe(649,900,631).IsEmpty && WeChatIdleComposer.Probe(792,944,910).IsEmpty,
            "不明确的编辑区不能请求焦点。");
    }

    internal static void IdleSidebarReturn()
    {
        const int oldAt=650;
        nint panel=95,editor=61;
        var box=new DesktopLink.Rect{Left=12,Top=5,Right=804,Bottom=949};
        var first=new byte[]{1,4,5};
        var second=new byte[]{1,4,6};
        var parked=new ArrowComposerWitness(Chat,box,second,editor,null,109,IdleObservedAt:oldAt)
            .Park(Chat,Chat.Handle,panel,panel,box);
        Check(parked is {Idle:true} && parked.IdleFresh(oldAt+120) &&
            !parked.IdleFresh(oldAt-1) && !parked.IdleFresh(oldAt+1251) &&
            !parked.Reproof(Chat,box,first,editor),"只能保留当前前台新会话的近期证据。");
        var press=new WeChatDraftQa.ComposerPress(Chat,box,second,oldAt+120,editor,
            WideCaret:true,ReturnFromOwnPanel:true,ExplicitForegroundPair:true);
        Check(press.MayReturnFromOwnPanel && press.Confirm(Chat,box,second,oldAt+121,true,false,false,editor:editor)==false,
            "切回已测空框不是写入许可，实际看见光标才允许填入。");
        Check(press.Confirm(Chat,box,first,oldAt+121,true,false,true,editor:editor)==null &&
            press.Confirm(Chat,box,second,oldAt+121,true,false,true,editor:91)==null &&
            press.Confirm(Chat,box,second,oldAt+121,true,true,true,editor:editor)==null &&
            press.Confirm(Chat,box,second,oldAt+121,true,false,true,editor:editor)==true,
            "切回期间更换同一窗口下的会话、控件或进入搜索均不得写入。");
    }

    internal static void PanelFirstGesture()
    {
        const int start=100;
        nint sidebar=95;
        var area=new DesktopLink.Rect{Left=12,Top=5,Right=804,Bottom=949};
        var arrival=new WeChatDraftQa.PanelArrival(Chat,area,start);
        var shifted=area;
        shifted.Left++;
        Check(arrival.Allows(Chat,sidebar,sidebar,area,start) &&
            !arrival.Allows(Chat,sidebar,Chat.Handle,area,start) &&
            !arrival.Allows(Chat,sidebar,sidebar,shifted,start) &&
            !arrival.Allows(Chat with {},sidebar,sidebar,area,start) &&
            arrival.Allows(Chat,sidebar,sidebar,area,start+4000) &&
            !arrival.Allows(Chat,sidebar,sidebar,area,start-1),
            "停留在同一次侧栏前台阶段后仍可验证当前输入框，但不能沿用旧窗口。");
        Check(WeChatDraftQa.PanelArrival.FromBound(Chat.Handle,Chat.Handle,0,-1,start) &&
            WeChatDraftQa.PanelArrival.FromBound(Chat.Handle,0,Chat.Handle,start-99,start) &&
            !WeChatDraftQa.PanelArrival.FromBound(Chat.Handle,0,Chat.Handle,start-101,start) &&
            !WeChatDraftQa.PanelArrival.FromBound(Chat.Handle,0,sidebar,start-1,start) &&
            !WeChatDraftQa.PanelArrival.FromBound(Chat.Handle,sidebar,Chat.Handle,start-1,start),
            "缺少原窗口消息只能使用刚刚确证的前台窗口，不能覆盖另一个窗口或复用旧记录。");
        using var sample=new System.Drawing.Bitmap(WeChatDraftHeader.Width(area.Width),WeChatDraftHeader.Height);
        using (var g=System.Drawing.Graphics.FromImage(sample)) g.Clear(System.Drawing.Color.White);
        Check(WeChatDraftHeader.ReadVisibleTitle(sample)==null,"没有渲染完标题的空窗不能被确认。");
        int x=WeChatDraftHeader.TitleX-WeChatDraftHeader.X+6, y=WeChatDraftHeader.TitleY-WeChatDraftHeader.Y+5;
        using (var g=System.Drawing.Graphics.FromImage(sample))
            g.FillRectangle(System.Drawing.Brushes.Black,x,y,8,12);
        var first=WeChatDraftHeader.ReadVisibleTitle(sample);
        Check(first is {SearchActive:false} && WeChatDraftHeader.Read(sample)!.Failure(first.Title)==null,
            "侧栏激活后读到的实体标题应与返回前台后使用同一指纹。");
        sample.SetPixel(x+12,y,System.Drawing.Color.Black);
        var second=WeChatDraftHeader.ReadVisibleTitle(sample)!;
        var click=new WeChatDraftQa.ComposerPress(Chat,area,first!.Title,start,WideCaret:true,
            ReturnFromOwnPanel:true,ExplicitForegroundPair:true,FromPanelPresentation:true);
        Check(click.Confirm(Chat,area,first.Title,start,true,false,false,editor:61)==false &&
            click.Confirm(Chat,area,second.Title,start,true,false,true,editor:61)==null &&
            click.Confirm(Chat,shifted,first.Title,start,true,false,true,editor:61)==null &&
            click.Confirm(Chat,area,first.Title,start,true,true,true,editor:61)==null &&
            click.Confirm(Chat,area,first.Title,start,true,false,true,editor:61)==true,
            "首击只可记当前新标题；跨聊天、搜索、移窗或无实际光标不能填入。");

        // Exercise the actual return controller with a new title on the
        // same HWND; it initially presents a blank Qt editor with no caret.
        int returns=0,readings=0;
        long now=start+4000;
        nint active=sidebar;
        var current=new WeChatDraftQa.ComposerPress(Chat,area,second.Title,now,WideCaret:true,
            ReturnFromOwnPanel:true,ExplicitForegroundPair:true,FromPanelPresentation:true);
        var ok=current.RecheckFromSidebar(sidebar,()=>!arrival.Box.Equals(shifted) && now-start<5000,
            ()=>active,hwnd=>{
                Check(hwnd==Chat.Handle && active==sidebar,"仅可从自己的侧栏回到原绑定窗。");
                active=hwnd; returns++; return true;
            },()=>now,()=>current.Confirm(Chat,area,second.Title,now,active==Chat.Handle,false,++readings==2,editor:61),
            ms=>{now+=ms; return Task.CompletedTask;}).GetAwaiter().GetResult();
        Check(ok && returns==1 && readings==2,"同窗口已切新会话时，真实光标可一次获准，初始无光标不能写。");
    }

    internal static void LongArrowText()
    {
        var longLine=new string('字',200);
        Check(WeChatQaClipboard.NeedsPreviewPacket(longLine,true) &&
            !WeChatQaClipboard.NeedsPreviewPacket(longLine,false) &&
            !WeChatQaClipboard.NeedsPreviewPacket("短话术",true) &&
            WeChatQaClipboard.NeedsPreviewPacket("第一段\n第二段",true),
            "左箭头的长单段不应让微信逐字接收；双击和短句不改变。");
        var text=new ArrowTextCue(new byte[]{0,1,2});
        Check(!text.Stable(new byte[]{1,1,2},0) &&
            !text.Stable(new byte[]{1,1,2},35) &&
            !text.Stable(new byte[]{1,2,2},52) &&
            text.Stable(new byte[]{1,2,2},92) &&
            !text.Stable(new byte[]{0,1,2},105) &&
            !text.Stable(new byte[]{1,2,2},116),"只有稳定变化且不是之前的文本才允许复核尾部。");
        var pane=ArrowTextCue.Area(792,944,699);
        Check(pane.Height>180 && pane.Bottom<900 && pane.Right<780,"长文本判定没有覆盖编辑区底部或吞入工具栏。");
        var pixels=Enumerable.Repeat(unchecked((int)0xfffafafa),pane.Width*pane.Height).ToArray();
        for (int y=177;y<191;y++) pixels[y*pane.Width+pane.Width-8]=unchecked((int)0xff07c160);
        Check(WeChatMixedCaret.HasTextTailCaret(pixels,pane.Width,pane.Height) &&
            !WeChatMixedCaret.HasVisibleCaret(pixels,pane.Width,pane.Height),
            "前一版窄框无法看见的末行光标现在应只在纯文字路径明确辨认。");
        for (int y=177;y<191;y++) pixels[y*pane.Width+30]=unchecked((int)0xff07c160);
        Check(!WeChatMixedCaret.HasTextTailCaret(pixels,pane.Width,pane.Height),"有两个可能的插入点时不可发送。");
    }

    internal static void ResizedCaret()
    {
        foreach(int frame in new[]{650,792,806,960,1120,1450})
        {
            int width=frame-339;
            var pixels=Enumerable.Repeat(unchecked((int)0xfff5f5f5),width*132).ToArray();
            for(int y=8;y<36;y++) pixels[y*width+width-14]=unchecked((int)0xff07c160);
            Check(WeChatMixedCaret.HasVisibleCaret(pixels,width,132),"宽度调整时无法继续");
            for(int y=8;y<36;y++) pixels[y*width+40]=unchecked((int)0xff07c160);
            Check(!WeChatMixedCaret.HasVisibleCaret(pixels,width,132),"多个光标未拒绝");
        }
        Check(!WeChatMixedCaret.HasVisibleCaret(new int[1112*132],1112,132),"未拒绝超限画面");
        var owned=new System.Drawing.Rectangle(305,699,453,176);
        var near=WeChatMixedCaret.NearPressArea(owned,707,745);
        Check(near is {} contained && owned.Contains(contained) && contained.Contains(707,745) &&
            WeChatMixedCaret.NearPressArea(owned,304,745)==null &&
            WeChatMixedCaret.NearPressArea(owned,707,697)==null &&
            WeChatMixedCaret.NearPressArea(owned,707,875)==null,
            "只有在本微信输入区内的真实点击可以缩小复核范围，不能扫到其他控件。");
    }

    internal static void OwnPanelArrowWitness()
    {
        var box=new DesktopLink.Rect{Left=12,Top=5,Right=804,Bottom=949};
        var header=new byte[]{12,45,31};
        var point=new WeChatDraftQa.Point{X=520,Y=733};
        nint panel=95,editor=61;
        var witness=new ArrowComposerWitness(Chat,box,header,editor,point,109);
        Check(!witness.CanReturn(Chat,panel,panel,box) &&
            witness.Reproof(Chat,box,header,editor) &&
            !witness.Reproof(Chat,box,new byte[]{12,45,32},editor) &&
            !witness.Reproof(Chat,box,header,editor+1),"只有现有的原微信输入框可以交回，不能借用外窗或变化的会话。");
        var parked=witness.Park(Chat,Chat.Handle,panel,panel,box);
        var moved=box; moved.Left++;
        Check(parked!=null && parked.CanReturn(Chat,panel,panel,box) &&
            !parked.CanReturn(Chat,105,panel,box) &&
            !parked.CanReturn(Chat with { },panel,panel,box) &&
            !parked.CanReturn(Chat,panel,panel,moved) &&
            witness.Park(Chat,105,panel,panel,box)==null &&
            witness.Park(Chat,Chat.Handle,panel,105,box)==null,
            "只能由原微信直接交到本侧栏。前台、尺寸或绑定变化后不允许借用；停留多久不是许可依据。");
        var pending=new WeChatDraftQa.ComposerPress(Chat,box,header,400,editor,WideCaret:true,
            EditorPointer:point,ReturnFromOwnPanel:true);
        Check(pending.MayReturnFromOwnPanel && pending.Confirm(Chat,box,header,1300,true,false,true,editor:editor)==true &&
            pending.Confirm(Chat,box,header,1300,false,false,true,true,editor)==null &&
            pending.Confirm(Chat,box,header,1300,true,false,true,editor:editor+1)==null &&
            (pending with {EditorPointer=null}).MayReturnFromOwnPanel==false,
            "侧栏只能交回原框；只有回到原前台且原输入框光标确证后才能写入。");

        // A logical conversation can change under the same exact window
        // and input-owner handles. Reject A's old evidence without rejecting
        // a new explicit arrow in a legitimately focused B.
        byte[] secondTitle={9,17,23};
        var secondPointer=new WeChatDraftQa.Point{X=625,Y=749};
        Check(pending.ArrowPointerFor(Chat,box,header,editor,600) is {X:520,Y:733} &&
            pending.ArrowPointerFor(Chat,box,secondTitle,editor,600)==null &&
            pending.ArrowPointerFor(Chat,box,header,editor+1,600)==null &&
            pending.ArrowPointerFor(Chat,moved,header,editor,600)==null &&
            pending.ArrowPointerFor(Chat,box,header,editor,2500)==null,
            "An earlier physical hint cannot cross a live chat, control, frame or deadline.");

        // Selecting a conversation can give focus to B while the pointer
        // stays in the chat list. Only a verified full-pane caret can create
        // that passive source. A stale/near-pointer result is insufficient.
        Check(ArrowComposerWitness.FromOwnedCaret(Chat,box,secondTitle,editor,null,109,false,true)==null &&
            ArrowComposerWitness.FromOwnedCaret(Chat,box,secondTitle,editor,null,109,false,false)==null &&
            ArrowComposerWitness.FromOwnedCaret(Chat,box,secondTitle,0,null,109,true,false)==null &&
            ArrowComposerWitness.FromOwnedCaret(Chat,box,secondTitle,editor,secondPointer,109,false,true) != null,
            "No cursor location or nearby mark can authorize a passively owned composer.");
        var passive=ArrowComposerWitness.FromOwnedCaret(Chat,box,secondTitle,editor,null,109,true,false);
        var passiveParked=passive?.Park(Chat,Chat.Handle,panel,panel,box);
        Check(passiveParked is {Pointer:null} && passiveParked.CanReturn(Chat,panel,panel,box) &&
            !passiveParked.CanReturn(Chat,105,panel,box) &&
            !passiveParked.Reproof(Chat,box,header,editor),
            "A passively witnessed current composer can park, but only across its own exact panel transition.");
        var passivePress=new WeChatDraftQa.ComposerPress(Chat,box,secondTitle,650,editor,
            WideCaret:true,ReturnFromOwnPanel:true,PassiveArrowCaret:true);
        Check(passivePress.MayReturnFromOwnPanel &&
            passivePress.Confirm(Chat,box,secondTitle,720,true,false,false,editor:editor)==false &&
            passivePress.Confirm(Chat,box,header,720,true,false,true,editor:editor)==null &&
            passivePress.Confirm(Chat,box,secondTitle,720,true,false,true,editor:editor+1)==null &&
            passivePress.Confirm(Chat,box,secondTitle,720,true,false,true,editor:editor)==true,
            "A blink, old title or other native focus cannot grant fill after the passive return.");

        var second=new WeChatDraftQa.ComposerPress(Chat,box,secondTitle,650,editor,WideCaret:true,
            EditorPointer:secondPointer);
        Check(parked!.Reproof(Chat,box,secondTitle,editor)==false &&
            second.Confirm(Chat,box,secondTitle,720,true,false,true,editor:editor)==true &&
            second.Confirm(Chat,box,secondTitle,720,true,false,true,editor:editor+1)==null,
            "A fresh current chat can be proved, but the previous parked source cannot adopt it.");

        byte[] visible=secondTitle;
        int submissions=0;
        bool BoundAtClick()=>second.Confirm(Chat,box,visible,740,true,false,true,editor:editor)==true;
        var afterSwitch=new WeChatArrowTrial.Pending(BoundAtClick,()=>{
            submissions++;
            return WeChatArrowOutcome.Requested;
        });
        afterSwitch.PrefillAccepted();
        visible=header;
        Check(afterSwitch.Finish(true,BoundAtClick)==WeChatArrowOutcome.DraftOnly && submissions==0,
            "A switch after the B arrow click cannot submit to A even if handle and editor coincide.");
        visible=secondTitle;
        Check(afterSwitch.Finish(true,BoundAtClick)==WeChatArrowOutcome.NoPrefill && submissions==0,
            "Returning to B never replays the already consumed arrow.");
        var newClick=new WeChatArrowTrial.Pending(BoundAtClick,()=>{
            submissions++;
            return WeChatArrowOutcome.Requested;
        });
        newClick.PrefillAccepted();
        Check(newClick.Finish(true,BoundAtClick)==WeChatArrowOutcome.Requested && submissions==1,
            "A fresh explicit arrow in the currently proved composer submits once.");
    }

    internal static void ForegroundAfterSend()
    {
        var area=new DesktopLink.Rect{Left=12,Top=5,Right=790,Bottom=942};
        var moved=area; moved.Top++;
        var title=new byte[]{12,31,11};
        nint focus=58;
        long now=400;
        var draft=new WeChatDraftQa.ComposerPress(Chat,area,title,now,focus);
        Check(draft.Confirm(Chat,area,title,now+500,true,false,false,editor:focus)==false,
            "原输入框的光标闪灭只能等待，不能填入。");
        Check(draft.Confirm(Chat,area,title,now+630,true,false,true,editor:focus)==true,
            "发送之后确实重新看到原输入框的光标才可继续双击。");
        Check(draft.Confirm(Chat,area,title,now+500,false,false,true,true,focus)==null &&
            draft.Confirm(Chat,area,title,now+500,true,false,true,editor:0)==null &&
            draft.Confirm(Chat,area,title,now+500,true,false,true,editor:59)==null &&
            draft.Confirm(Chat,area,title,now+500,true,true,true,editor:focus)==null &&
            draft.Confirm(Chat,area,new byte[]{12,31,10},now+500,true,false,true,editor:focus)==null &&
            draft.Confirm(Chat,moved,title,now+500,true,false,true,editor:focus)==null &&
            draft.Confirm(Chat,area,title,now+851,true,false,true,editor:focus)==null &&
            draft.Confirm(Chat with {},area,title,now+500,true,false,true,editor:focus)==null,
            "更换实际控件、会话、窗口、前台、搜索或超时必须失效。");
        nint sidebar=89;
        int requests=0,observations=0;
        Check(!draft.RecheckFromSidebar(sidebar,()=>true,()=>sidebar,_=>{requests++;return true;},
            ()=>now,()=>{observations++;return true;},_=>Task.CompletedTask).GetAwaiter().GetResult() &&
            requests==0 && observations==0,"仅靠前台光标的双击预核不得在侧栏请求回窗或读取背景。");
    }

    internal static void InterruptedMixed()
    {
        var parts=new WechatMixedDraft.Part[]{new("前",null),new(null,new byte[]{1}),new("后",null)};
        const int app=41,editor=42;
        foreach(var scenario in new[]{"ok","switch","hidden","owner","click","escape"})
        {
            var watch=new WeChatDraftQa.MixedWatch(app,editor,true);
            Check(watch.Observe(app,editor,true,false) && watch.Observe(app,editor,false,false),
                "原双击松开不能取消图文");
            int dispatched=0;
            var issue=WechatMixedDraft.FillOrdered(parts,()=>watch.Observe(app,editor,false,false),p=>{
                if (++dispatched==1)
                {
                    // A single intervening timer change followed by a return
                    // would be invisible to the ordinary per-part check.
                    watch.Observe(scenario=="switch"?77:scenario=="hidden"?0:app,
                        scenario=="owner"?91:editor,scenario=="click",scenario=="escape");
                }
                return Task.FromResult<string?>(null);
            }).GetAwaiter().GetResult();
            Check(scenario=="ok" ? issue==null && dispatched==3 && !watch.Cancelled :
                issue!=null && dispatched==1 && watch.Cancelled,"图文中途切出又返回不应重放："+scenario);
        }
        Check(!new WeChatDraftQa.MixedWatch(app,editor,false).Observe(app,editor,true,false),
            "起始时已经松开，后续点击不得当作原双击");
    }

    internal static void SidebarBlink(bool positive)
    {
        var panel=(IntPtr)11;
        var other=(IntPtr)22;
        var box=new DesktopLink.Rect { Left=12,Top=5,Right=790,Bottom=917 };
        var moved=box; moved.Top++;
        var title=new byte[]{41,55,70};
        var click=new WeChatDraftQa.ComposerPress(Chat,box,title,0);
        foreach (string scenario in positive ? new[]{"visible","blink","handoff"} :
            new[]{"late","lost","third","unknown","epoch","title","search","moved","rebound","none","back","expiredDuringRead"})
        {
            long now=scenario=="late" ? 851 : 638; // observed 03: 638 ms at the second press
            var active=scenario=="lost" ? other : panel;
            int epoch=1, requests=0, captures=0;
            var ok=click.RecheckFromSidebar(panel,()=>epoch==1,()=>active,hwnd=>{
                Check(hwnd==Chat.Handle && active==panel,"只能从自己的侧栏请求回原会话。");
                requests++;
                if (scenario=="handoff") active=IntPtr.Zero;
                return true;
            },()=>now,()=>{
                Check(active==Chat.Handle,"不得在侧栏或其他窗口读屏。");
                captures++;
                bool? seen=click.Confirm(scenario=="rebound" ? Chat with {} : Chat,
                    scenario=="moved" ? moved : box,scenario=="title" ? new byte[]{1} : title,
                    now,true,scenario=="search",scenario!="none" && (scenario!="blink" || captures>1));
                if (scenario=="back") active=panel;
                if (scenario=="expiredDuringRead") now=851;
                return seen;
            },ms=>{
                now+=ms;
                if (scenario=="epoch") epoch++;
                active=scenario=="third" ? other : scenario=="unknown" ? IntPtr.Zero : Chat.Handle;
                return Task.CompletedTask;
            },scenario=="handoff" ? new WeChatDraftQa.ReturnGap(()=>now) : null).GetAwaiter().GetResult();
            Check(ok==positive,"光标复核异常："+scenario);
            Check(requests==(scenario is "late" or "lost" ? 0 : 1),"未及时停止或重复请求："+scenario);
            if (scenario is "late" or "lost" or "third" or "unknown" or "epoch")
                Check(captures==0,"失焦或过期后仍在读屏。");
            if (positive) Check(now<=850 && captures==(scenario=="blink" ? 2 : 1),"没有在原期限内重新确认光标。");
        }
    }

    internal static void TransientZero(bool positive)
    {
        var panel=(IntPtr)11;
        var other=(IntPtr)22;
        foreach (string scenario in positive ? new[]{"single","timer","twice","jitter","nearLimit"} :
            new[]{"initial","refused","expired","third","noReturn","slow","slowRequest","epoch","lateRead"})
        {
            var active=scenario=="initial" ? IntPtr.Zero : panel;
            int requests=0, waits=0, polls=0;
            long now=scenario=="expired" ? 985 : 563, epoch=1, started=now;
            var gap=new WeChatDraftQa.ReturnGap(()=>now);
            Check(!gap.HoldZero(),"未请求时不得等待。");
            bool ok=WeChatDraftQa.ReturnFromSidebar(panel,Chat.Handle,
                ()=>epoch==1 && WeChatQaSamples.CanReturnToBoundEditor(true,0,now),()=>{
                    Check(now-started<200,"超过 200ms 后不应再次读取前台。");
                    if (++polls==3 && scenario=="lateRead") now=started+201;
                    return active;
                },hwnd=>{
                    Check(active==panel && hwnd==Chat.Handle,"只能回到已核验的聊天窗口。");
                    requests++; active=IntPtr.Zero;
                    if (scenario=="jitter") now+=16;
                    if (scenario=="slowRequest") now+=200;
                    return scenario!="refused";
                },ms=>{
                    Check(ms==Math.Min(20,200-(now-started)) && active==IntPtr.Zero,"等待超出回窗预算。");
                    waits++;
                    if (scenario=="timer")
                        for (int n=0;n<6;n++) Check(gap.HoldZero(),"同一瞬间的计时器采样不得重复扣减等待次数。");
                    now+=scenario switch { "slow"=>201, "jitter"=>78, "nearLimit" when waits==1=>188,
                        "nearLimit"=>11, _=>ms };
                    if (scenario=="epoch") epoch++;
                    if (scenario!="noReturn" && (scenario is not ("twice" or "nearLimit") || waits==2))
                        active=scenario=="third" ? other : Chat.Handle;
                    return Task.CompletedTask;
                },gap).GetAwaiter().GetResult();
            Check(ok==positive && !gap.Active && !gap.HoldZero(),"空前台回窗误判或保留过期授权："+scenario);
            Check(requests==(scenario=="initial" ? 0 : 1),"重复请求返回："+scenario);
            Check(waits==(scenario is "initial" or "refused" or "slowRequest" ? 0 : scenario=="noReturn" ? 10 :
                scenario is "twice" or "nearLimit" ? 2 : 1),"超出等待上限："+scenario);
        }
    }

    internal static void NativeEditorObservationHandoff()
    {
        var sidebar=(nint)17;
        var chat=Chat.Handle;
        var other=(nint)91;
        const long evidence=29391;
        const long observed=29828;
        bool CanRetain(WeChatDraftQa.EditorOwnerProbe sample,nint current,long at=observed) =>
            sample.UnreadOnOwnSidebar(sidebar) &&
            WeChatQaSamples.CanParkFreshProofOnOwnSidebar(chat,sample.ObservedForeground,current,
                chat,sidebar,true,true,true,evidence,at);
        var skipped=new WeChatDraftQa.EditorOwnerProbe(WeChatDraftQa.EditorOwnerProbeKind.NotForeground,sidebar,0);
        Check(CanRetain(skipped,sidebar) && CanRetain(skipped,sidebar,evidence+1000),
            "标题通过后在读取输入归属前切到侧栏，只保留旧 1 秒凭证。");
        Check(!CanRetain(skipped,sidebar,evidence+1001) && !CanRetain(skipped,0) && !CanRetain(skipped,other),
            "本次侧栏取样不能挽回超时或事后跳到其他窗口。");
        foreach (var kind in Enum.GetValues<WeChatDraftQa.EditorOwnerProbeKind>().Where(k=>k!=skipped.Kind))
            Check(!CanRetain(skipped with { Kind=kind },sidebar),"实际归属检测失败时不得因为后来切到侧栏保留旧凭证："+kind);
        foreach (var active in new[]{(nint)0,other,chat})
            Check(!CanRetain(skipped with { ObservedForeground=active },sidebar),"其他/未知前台不能在之后的侧栏取样恢复。");
        Check(!CanRetain(skipped with {Editor=other},sidebar),"得到不同的输入框句柄不能作为未读取。");
    }

    internal static void Routed(string root,bool retry,bool? replayRebindBetweenClicks=null)
    {
        var store=new LibraryStore(Path.Combine(root,"focus-"+retry+"-"+replayRebindBetweenClicks));
        var parent=store.Data.Categories[0];
        const string message="合成验收 02🙂\r\nhttps://example.invalid/check?a=2&b=3";
        Entry Add(string title,string body) => store.SaveEntry(new Entry{ Title=title, CategoryId=parent.Id,
            Parts=new(){new(){Text=body}} },Array.Empty<Category>(),null);
        var one=Add("话术 A","不要填入此项");
        var two=Add("话术 B",message);
        var draft=new DelayedDraft();
        var mode=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window=new MainWindow(store,Chat,draft);
        try
        {
            var tab=window.CategoryRail.Children.OfType<ToggleButton>().Single(t=>Equals(t.Tag,parent.Id));
            tab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var size=new Size(410,760);
            window.RootLayout.Measure(size); window.RootLayout.Arrange(new Rect(size)); window.RootLayout.UpdateLayout();
            var list=window.EntryList;
            var first=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(one);
            var second=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(two);
            list.SelectedItem=one;
            string Notice()=>window.NoticeText.Text;
            if(replayRebindBetweenClicks is bool rebind)
            {
                // Native QA trace: Ready at 35891, first click at 36250,
                // second at 36391; the check at each click reported NoBinding.
                // The fixture injects that missing proof. It does not claim
                // to recreate the native cause that revoked it.
                draft.Focus=true;
                draft.GestureEpoch=9;
                window.FreshComposerObserved(Chat);
                draft.Focus=false;
                draft.GestureEpoch=10;
                draft.GestureBlock=WeChatDraftQa.RetryHint;
                Down(first,1,359);
                Check(Notice()=="" && draft.Inputs.Count==0,"首个未绑定点击不应自动填入或先行误报。");
                if(rebind)
                {
                    draft.Focus=true; draft.GestureEpoch=11;
                    window.FreshComposerObserved(Chat);
                }
                Down(first,2,500);
                Check(draft.Checked==2 && draft.Inputs.Count==0 && Notice().Contains("未填入") && Notice().Contains("未发送"),
                    "一对点击不能借中途获取的证据或未绑定的旧证据派发。");
                draft.Focus=true; draft.GestureEpoch=12;
                window.FreshComposerObserved(Chat);
                Down(first,2,541);
                Check(draft.Inputs.Count==0,"重获光标或收到晚到的第二击不能重放旧话术。");
                draft.Finish.SetResult(true);
                Down(second,1,650); Down(second,2,790);
                Check(draft.Inputs.SequenceEqual(new[]{message}) && Notice().Contains("未发送") && !Notice().Contains("未填入"),
                    "新证据和新双击恢复后，应只填一次新选中的话术。");
                return;
            }
            if (!retry)
            {
                Down(first,1);
                Check(Notice()=="" && draft.Inputs.Count==0,"单击误报双击失败。");
                Down(first,2);
                Check(Notice().Contains("未见光标") && draft.Inputs.Count==0,"未阻断失焦双击。");
                window.ClearActionNotice();
                Down(first,2); Down(first,3);
                Check(Notice()=="" && draft.Inputs.Count==0,"重复路由/三击重复报告。");
                draft.Focus=true;
                Down(first,1); draft.Focus=false; Down(first,2);
                Check(Notice().Contains("未见光标") && draft.Inputs.Count==0,"两击之间失焦仍执行了输入。");
                int checkedBefore=draft.Checked;
                Down(second,1); draft.Focus=true; Down(second,2);
                Check(draft.Checked==checkedBefore+2 && !Notice().Contains("未见光标") && Notice().Contains("未发送") &&
                    draft.Inputs.Count==0,"首击失败后也要复核第二击，不能借新焦点填入或沿用旧提示。");
                Down(first,1); draft.GestureEpoch++; Down(first,2);
                Check(draft.Inputs.Count==0 && Notice().Contains("未发送"),"不应把两个分别有效的不同凭据配为一次双击。");
                return;
            }
            // A recovery hint is not a ticket. There is no automatic retry or
            // retained failed row, even after a new, independent composer click.
            draft.GestureBlock=WeChatDraftQa.RetryHint;
            Down(first,1); Down(first,2);
            Check(Notice().Contains("当前聊天") && !Notice().Contains("按住") && Notice().Contains("未填入、未发送") &&
                draft.Inputs.Count==0 && !window.ActionNotice.IsHitTestVisible,"缺少可操作的点击恢复说明。");
            window.FreshComposerObserved(Chat with {});
            Check(Notice().Contains("未填入"),"其他窗口不得改变原提示。");
            draft.Focus=true; draft.GestureEpoch++;
            window.FreshComposerObserved(Chat);
            Check(Notice().Contains("重新双击") && draft.Inputs.Count==0,"恢复确认不得重试旧话术。");
            Down(first,2);
            Check(draft.Inputs.Count==0,"之前失败的双击不应复用。");
            window.ShowActionNotice("另一个操作的提示");
            window.FreshComposerObserved(Chat);
            Check(Notice()=="另一个操作的提示","确认输入框不应覆盖其他提示。");
            Down(first,1); Down(second,2);
            Check(draft.Inputs.Count==0,"跨话术误填。");
            window.ShowActionNotice("旧结果，未填入、未发送。");
            Down(second,1); Down(second,2);
            Check(draft.Inputs.SequenceEqual(new[]{message}),"填入不对应双击的实际行。");
            Check(!Notice().Contains("未填入"),"已启动填入却仍显示旧的失败提示。");
            draft.Focus=false;
            Down(second,2);
            Check(!Notice().Contains("未填入") && draft.Inputs.Count==1,"填入等待时发生重入。");
            draft.Finish.SetResult(true);
            window.Dispatcher.Invoke(()=>{},DispatcherPriority.Background);
            Check(!Notice().Contains("未填入") && Notice().Contains("未发送"),"异步结果未显示。");
            string outcome=Notice();
            Down(second,2); Down(second,3);
            Check(Notice()==outcome && draft.Inputs.Count==1,"已填入后因重复路由误报失败。");
        }
        finally { window.Close(); Application.Current.ShutdownMode=mode; }
    }
}
