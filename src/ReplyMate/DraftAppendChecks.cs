using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using G=System.Drawing;

namespace ReplyMate;

// Synthetic editor pixels only. The test never opens an HWND, attaches to a
// live process, touches a clipboard or dispatches input to another application.
internal static class DraftAppendChecks
{
    static readonly TargetWindow Chat=new((nint)9,42,"Weixin","synthetic","微信");
    static readonly DesktopLink.Rect Box=new(){Left=23,Top=130,Right=817,Bottom=1042};
    static readonly byte[] Title={1,7,4};
    static void Check(bool ok) { if(!ok) throw new InvalidOperationException("合成续填检查失败"); }

    static DraftSurface? Picture(string kind,int width=430,int height=106)
    {
        using var picture=new G.Bitmap(width,height);
        using var brush=new G.SolidBrush(G.Color.FromArgb(6,193,96));
        using (var g=G.Graphics.FromImage(picture))
        {
            g.Clear(G.Color.FromArgb(249,249,249));
            if (kind!="empty")
            {
                for (int x=4;x<180;x+=8) g.FillRectangle(G.Brushes.Black,x,7,5,9);
                if (kind=="edit") g.FillRectangle(G.Brushes.Gray,14,5,5,3);
                if (kind=="tail") g.FillRectangle(G.Brushes.Black,207,7,5,9);
                if (kind=="farTail") g.FillRectangle(G.Brushes.Black,width-8,7,5,9);
                if (kind=="selected") g.FillRectangle(G.Brushes.SkyBlue,24,2,95,19);
                if (kind=="two") g.FillRectangle(brush,26,2,2,19);
            }
            if (kind!="blink") g.FillRectangle(brush,kind=="empty" ? 2 : 182,2,kind=="wide" ? 8 : 2,19);
        }
        return DraftSurface.Read(picture);
    }
    static DraftAppend New() => new(Chat,Box,Title,6,(nint)9,new G.Rectangle(312,690,430,106),Picture("empty")!,100);
    internal static void Surface()
    {
        var blank=Picture("empty");
        var first=Picture("first");
        Check(blank?.Blank==true && first?.Blank==false && first.Same(Picture("first")));
        Check(!first!.Same(Picture("edit")));
        foreach(var bad in new[]{"tail","selected","two","blink","wide"}) Check(Picture(bad)==null);
        var item=New();
        item.Accepted(120);
        Check(item.Witness(null,130) && !item.Ready && item.LastVisible==-1);
        Check(item.Witness(first,200) && !item.Ready);
        item.Complete(null);
        Check(item.Ready && item.Witness(null,400) && item.LastVisible==200);
        Check(!item.Witness(Picture("edit"),520) && !item.Ready && !item.Claim());
        item=New(); item.Accepted(100);
        Check(!item.Witness(blank,220));
        item=New(); item.Accepted(100);
        Check(!item.Witness(first,951));
    }
    internal static void ResizedBand()
    {
        foreach (int width in new[]{650,778,792,806,960,1120,1450})
        foreach (int left in new[]{305,320,346})
        {
            var area=DraftSurface.Band(width,944,left,700)!.Value;
            Check(area.Left==left && area.Right==width-24 && area.Top==700 && area.Height==114);
            int w=area.Width,h=area.Height;
            Check(Picture("empty",w,h)?.Blank==true &&
                Picture("first",w,h)?.Same(Picture("first",w,h))==true &&
                Picture("farTail",w,h)==null && Picture("selected",w,h)==null);
        }
        Check(DraftSurface.Band(650,680,346,504) is {Width:280,Height:70} &&
            DraftSurface.Band(1450,1300,305,1070) is {Width:1121,Height:114} &&
            DraftSurface.Band(649,944,320,700)==null && DraftSurface.Band(1451,944,320,700)==null &&
            DraftSurface.Band(792,944,320,500)==null && DraftSurface.Band(792,944,320,769)==null &&
            DraftSurface.Band(792,944,347,700)==null && DraftSurface.Band(792,944,304,700)==null &&
            Picture("first",279,70)==null && Picture("first",1122,114)==null);
    }
    internal static void Guards()
    {
        var item=New(); byte[] other={1,7,5};
        var moved=Box; moved.Top++;
        Check(item.Valid(Chat,Box,Title,6,5100) && !item.Valid(Chat,Box,Title,6,5101));
        Check(!item.Valid(Chat with {},Box,Title,6,200) && !item.Valid(Chat,moved,Title,6,200) &&
            !item.Valid(Chat,Box,Title,7,200) && !item.Valid(Chat,Box,other,6,200));
        Check(item.ConfirmSession((nint)9,Title,true,false) && !item.ConfirmSession((nint)9,Title,true,true) &&
            !item.ConfirmSession((nint)9,other,true,false) && !item.ConfirmSession((nint)27,Title,true,false) &&
            !item.ConfirmSession((nint)9,Title,false,false));
        item.Complete(null);
        Check(!item.Ready && !item.Claim());
        foreach (var issue in new[]{WeChatQaClipboard.PartialInput,WeChatQaClipboard.UnknownInput,
            PreviewClipboard.ChangedAfterPaste,PreviewClipboard.RestoreIssue,"不可用",null})
        {
            item=New(); item.Accepted(120); Check(item.Witness(Picture("first"),180));
            item.Complete(issue);
            Check(item.Claim()==(issue==null) && !item.Claim());
        }
    }
    internal static void FastRowRelease()
    {
        DraftAppend Seed()
        {
            var item=new DraftAppend(Chat,Box,Title,6,(nint)9,new G.Rectangle(312,690,430,106),Picture("empty")!,66703);
            item.Accepted(66703);
            item.Complete(null);
            Check(item.Witness(Picture("first"),67328) && item.Ready);
            return item;
        }
        var valid=Seed();
        Check(!valid.HoldUp(70891,70891) && valid.RowDown("a",70875,70875,true) && !valid.Ready);
        Check(!valid.RowDown("a",70876,70876,true) && valid.HoldUp(70891,70891) && !valid.HoldUp(70892,70892));
        Check(!valid.Claim() && valid.RowUp("a",70891,70904) && valid.Ready && !valid.PendingUp);
        Check(valid.Valid(Chat,Box,Title,6,71016) && valid.Claim() && !valid.Claim() &&
            valid.Witness(Picture("first"),71117) && !valid.Valid(Chat,Box,Title,6,71704));
        foreach (var scenario in new[]{"other","key","late","before"})
        {
            var item=Seed();
            Check(item.RowDown("a",70875,70875,true) && item.HoldUp(70891,70891));
            Check(!item.RowUp(scenario=="other"?"b":"a",scenario=="key"?70890:70891,
                scenario=="late"?70992:scenario=="before"?70890:70904) && !item.Ready && !item.Claim());
        }
        var wrap=Seed();
        Check(wrap.RowDown("a",70875,70875,true) && wrap.HoldUp(uint.MaxValue,70891) &&
            wrap.RowUp("a",-1,70900) && wrap.Ready);
        var held=Seed();
        Check(held.RowDown("a",70875,70875,true) && !held.HoldPanelPulse(false,true,70891) &&
            !held.HoldPanelPulse(true,false,70891) && held.HoldPanelPulse(true,true,70891) &&
            !held.HoldPanelPulse(true,true,70892) && !held.Ready && !held.PanelCurrent(false) &&
            held.RowUp("a",70928,70928) && !held.PanelCurrent(false) && held.PanelCurrent(true) &&
            held.Claim() && held.PanelCurrent(false));
        var pt=new G.Point(120,280);
        foreach (string scenario in new[]{"paired","move","other","switch","late","key","stale"})
        {
            var after=Seed();
            Check(after.RowDown("a",70875,70875,true) && after.RowUp("a",70890,70890) &&
                !after.HoldPanelPulse(true,false,70891) && !after.HoldSecond(false,71000,pt,71000) &&
                after.HoldSecond(true,71000,pt,71000) && !after.Ready && !after.Claim() &&
                !after.HoldSecond(true,71001,pt,71001) && !after.PanelCurrent(false) &&
                !after.RowDown("b",71001,71001,true));
            bool paired=after.PairSecond(scenario!="switch",scenario=="other"?"b":"a",
                scenario=="key"?71065:scenario=="stale"?70999:71015,
                scenario=="move"?new(121,280):pt,scenario=="late"?71065:71015);
            Check(paired==(scenario=="paired") && after.Ready==paired && after.Claim()==paired);
        }
        var direct=Seed();
        Check(direct.RowDown("a",70875,70875,false) && !direct.HoldPanelPulse(true,true,70891) &&
            direct.MatchRowTick(70875,70891) && !direct.MatchRowTick(70875,70892) &&
            direct.RowUp("a",70900,70900) && direct.MatchRowTick(70900,70915) && !direct.HoldPanelPulse(true,false,70915));
        var stale=Seed();
        Check(stale.RowDown("a",70875,70875,true) && !stale.MatchRowTick(70875,70976) &&
            !stale.HoldPanelPulse(true,true,70976));
    }
    sealed class Synthetic : IListDraftGuard
    {
        internal readonly List<string> Writes=new();
        internal DraftAppend? Ticket;
        public bool QaListGestureAllowed()=>false; // ordinary single-click cannot append
        public bool QaDoubleClickAllowed()=>Writes.Count==0 || Ticket?.Ready==true;
        public bool ProtectMouseActivation()=>true;
        public string? GestureBlock=>"合成拦截";
        public string? ClipboardBlock=>null;
        public string AppLabel=>"微信";
        public bool UsedDirectInput=>false;
        public void CancelAppend()=>Ticket?.Revoke();
        public void RowPress(string id,int timestamp)
        {
            if (Ticket!=null) Check(Ticket.RowDown(id,timestamp,600,true) && Ticket.HoldUp(101,610) && !Ticket.Ready);
        }
        public void RowRelease(string id,int timestamp)
        {
            if (Ticket is not {Held:true} ticket) return;
            Check(ticket.RowUp(id,timestamp,618) && ticket.HoldSecond(true,100,new(20,20),725));
        }
        public bool QaSecondClickAllowed(string id,int timestamp)
        {
            if (Ticket is {AwaitingSecond:true} ticket &&
                !ticket.PairSecond(true,id,timestamp,new(20,20),740)) return false;
            return QaDoubleClickAllowed();
        }
        public Task<bool> TryFill(string text,bool fromListGesture)=>throw new InvalidOperationException("错误的路由");
        public Task<bool> TryDoubleClick(string text)
        {
            if (Writes.Count==0)
            {
                Ticket=New();
                Ticket.Accepted(150);
                Check(Ticket.Witness(Picture("first"),200));
                Ticket.Complete(null);
            }
            else Check(Ticket!=null && Ticket.Claim() && Ticket.Witness(Picture("first"),660));
            Writes.Add(text);
            return Task.FromResult(true);
        }
    }
    internal static void Rows(string root)
    {
        foreach (string mode in new[]{"direct","nested","conflict","cancel"})
        {
            var store=new LibraryStore(Path.Combine(root,"append-"+mode));
            var parent=store.Data.Categories[0];
            var child=new Category{Name="样例",ParentId=parent.Id};
            Entry Save(string title,string text,string category,Category[] add)=>store.SaveEntry(
                new Entry{Title=title,CategoryId=category,Parts=new(){new(){Text=text}}},add,null);
            var direct=Save("欢迎语","您好！",parent.Id,Array.Empty<Category>());
            var nested=Save("确认需求","想了解哪类活动？",child.Id,new[]{child});
            var draft=new Synthetic();
            var old=Application.Current.ShutdownMode;
            Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var w=new MainWindow(store,Chat,draft);
            try
            {
                var tab=w.CategoryRail.Children.OfType<ToggleButton>().Single(b=>Equals(b.Tag,parent.Id));
                tab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                w.ShowSavedEntry(nested.Id);
                var size=new Size(410,760);
                w.RootLayout.Measure(size); w.RootLayout.Arrange(new Rect(size)); w.RootLayout.UpdateLayout();
                ListBoxItem Row(Entry row)=>(ListBoxItem)w.EntryList.ItemContainerGenerator.ContainerFromItem(row);
                var a=Row(mode=="nested" ? nested : direct);
                var b=Row(mode=="nested" ? direct : nested);
                void Press(ListBoxItem row,int count)=>DraftFocusChecks.Down(row,count);
                Check(nested.IsNestedInList && !direct.IsNestedInList);
                Press(a,1); Check(draft.Writes.Count==0); Press(a,2);
                Check(draft.Writes.Count==1 && draft.Ticket?.Ready==true);
                if (mode=="cancel")
                    w.RootLayout.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,110,MouseButton.Left)
                        {RoutedEvent=Mouse.PreviewMouseDownEvent});
                if (mode=="conflict") { Press(a,1); Press(b,2); }
                Press(b,1); Check(draft.Writes.Count==1); Press(b,2);
                Press(b,2); Press(b,3);
                if (mode is "conflict" or "cancel") Check(draft.Writes.Count==1);
                else Check(draft.Writes.Count==2 && string.Concat(draft.Writes)==
                    (mode=="nested" ? "想了解哪类活动？您好！" : "您好！想了解哪类活动？"));
            }
            finally { w.Close(); Application.Current.ShutdownMode=old; }
        }
    }
}
