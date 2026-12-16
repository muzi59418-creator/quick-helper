using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace ReplyMate;

public partial class MainWindow
{
    // Inject only the local, in-process fixture gesture in offscreen self-tests.
    internal MainWindow(LibraryStore store, QuickSendGesture localFixture) : this(store,portableWechatText:true)
        => quickSend = localFixture;
}

// Uses real, hidden WPF controls (including the native fixture HWND), a synthetic
// clock and focus signal. No foreground activation, clipboard or global keystrokes.
internal static class QuickSendChecks
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static IEnumerable<DependencyObject> Walk(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            yield return child;
            foreach (var nested in Walk(child)) yield return nested;
        }
    }

    static TargetWindow BindHidden(TestChatWindow chat)
    {
        var hwnd = new WindowInteropHelper(chat).EnsureHandle();
        // EnsureHandle does not attach the visual until Show(). Attach it without
        // showing or activating the window so the real identity check runs.
        HwndSource.FromHwnd(hwnd).RootVisual ??= chat;
        return new TargetWindow(hwnd,Environment.ProcessId,"ReplyMate",chat.Title,"本地测试窗口");
    }

    internal static void Arrow(string root)
    {
        var store = new LibraryStore(Path.Combine(root,"send-arrow"));
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var chat = new TestChatWindow();
        var target = BindHidden(chat);
        var gesture = new QuickSendGesture(() => target,() => store.Data,_ => true,() => 100);
        var window = new MainWindow(store,gesture);
        try
        {
            window.EntryList.SelectedIndex = 0;
            window.RootLayout.Measure(new Size(390,700));
            window.RootLayout.Arrange(new Rect(0,0,390,700));
            window.RootLayout.UpdateLayout();
            var row = (ListBoxItem)window.EntryList.ItemContainerGenerator.ContainerFromIndex(1);
            var arrow = Walk(row).OfType<Border>().Single(b => b.Name == "QuickSendArrow");
            Require(arrow.ActualWidth >= 26 && arrow.ActualHeight >= 26 && arrow.IsHitTestVisible &&
                !arrow.Focusable && MainWindow.IsQuickSendArrow(arrow) && !MainWindow.IsQuickSendArrow(row),
                "左箭头必须有单独的点击区域。");
            void ClickPart(RoutedEvent routedEvent)
            {
                var args = new MouseButtonEventArgs(Mouse.PrimaryDevice,1,MouseButton.Left) { RoutedEvent = routedEvent };
                arrow.RaiseEvent(args);
                Require(args.Handled,"左箭头未拦截鼠标事件。");
            }
            ClickPart(Mouse.PreviewMouseDownEvent);
            ClickPart(Mouse.PreviewMouseUpEvent);
            Require(window.NoticeText.Text.Contains("开启直接发送") && window.EntryList.SelectedIndex == 0,
                "箭头未优先拦截事件，或发送尚未开启时提示缺失。");
            var entry = (Entry)row.Content;
            entry.Parts = new() { new() { Text="前段🙂" },new() { Text="第二段  " } };
            var history = ((DockPanel)chat.Content).Children.OfType<ListBox>().Single();
            store.Data.Settings.DirectSend = true;
            ClickPart(Mouse.PreviewMouseDownEvent);
            Require(history.Items.Count == 0, "按下时不可发送。");
            ClickPart(Mouse.PreviewMouseUpEvent);
            Require(entry.UsedAt != null && window.EntryList.SelectedIndex == 0 && history.Items.Count == 1 &&
                ((TextBlock)history.Items[0]).Text == "第 1 条\n" + entry.PlainText && chat.EmptyComposer,
                "未发送点中的完整话术，或误用了上一条选中内容。");
            ClickPart(Mouse.PreviewMouseUpEvent);
            gesture.Begin(arrow,entry,2);
            ClickPart(Mouse.PreviewMouseUpEvent);
            window.EntryList.SelectedIndex = 1;
            var fillZone = Walk(row).OfType<Border>().Single(b => b.Name == "EntryFillZone");
            Require(MainWindow.IsEntryFillZone(fillZone) && !MainWindow.IsEntryFillZone(arrow) && !MainWindow.IsEntryFillZone(row), "Unexpected fill hit zone");
            window.EntryList.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,2,MouseButton.Left) {
                RoutedEvent = Control.MouseDoubleClickEvent, Source = fillZone
            });
            Require(history.Items.Count == 1 && window.TargetBar.Visibility == Visibility.Visible,
                "重复抬起或双击触发了第二次发送，或普通双击未路由到填入。");
        }
        finally { chat.Close(); window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    internal static void Affordance(string root)
    {
        var store = new LibraryStore(Path.Combine(root,"send-hints"));
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var chat = new TestChatWindow();
        var local = BindHidden(chat);
        TargetWindow? target = null;
        var gesture = new QuickSendGesture(() => target,() => store.Data,_ => true,() => 100);
        var window = new MainWindow(store,gesture);
        try
        {
            Border FirstArrow(ListBox list)
            {
                window.RootLayout.Measure(new Size(390,700));
                window.RootLayout.Arrange(new Rect(0,0,390,700));
                window.RootLayout.UpdateLayout();
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                return Walk(row).OfType<Border>().Single(b => b.Name == "QuickSendArrow");
            }
            void Hover(Border arrow, bool available, string reason)
            {
                arrow.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,1) { RoutedEvent = Mouse.MouseEnterEvent });
                Require(arrow.Cursor == (available ? Cursors.Hand : Cursors.No)
                    && arrow.Child is System.Windows.Shapes.Path glyph && glyph.IsEnabled == available
                    && !glyph.IsHitTestVisible && glyph.StrokeThickness == (available ? 1.9 : 1.5)
                    && arrow.IsHitTestVisible && !arrow.Focusable && arrow.ToolTip is string tip && tip.Contains(reason)
                    && !tip.Contains("左箭头只填入") && ToolTipService.GetIsEnabled(arrow)
                    && AutomationProperties.GetHelpText(arrow) == tip
                    && AutomationProperties.GetName(arrow) == (available ? "直发到本地测试会话" : "直发不可用"),
                    "悬停提示、可见状态或辅助名称与当前能力不一致：" + reason);
            }
            var main = FirstArrow(window.EntryList);
            Hover(main,false,"仅限本地测试");
            target = local;
            Hover(main,false,"未开启");
            store.Data.Settings.DirectSend = true;
            store.Data.Settings.SendToWeChatSelf = true;
            Hover(main,true,"本地测试会话");
            var entry = (Entry)main.DataContext;
            Require(gesture.Release(main,entry).GetAwaiter().GetResult() == null, "悬停误触发发送。");
            foreach (var name in new[] { "微信", "企业微信", "钉钉" })
            {
                target = local with { AppName=name, ProcessName="Weixin", Title="文件传输助手" };
                Hover(main,false,name + "直发不可用");
                Require(gesture.Begin(main,entry,1) == (string)main.ToolTip &&
                    gesture.Release(main,entry).GetAwaiter().GetResult() == null,
                    "点击与悬停的直发能力或提示不一致。");
            }
            // Local and self-helper flags remain set: neither a familiar title nor a
            // previously active local arrow may authorize a newly selected chat.
            foreach (var title in new[]{"测试群","文件传输助手","其他会话"})
            {
                target = local;
                Hover(main,true,"本地测试会话");
                Require(gesture.Begin(main,entry,1) == null,"合成本地箭头未就绪。");
                target = local with { AppName="微信", ProcessName="Weixin", Title=title };
                bool stopped;
                try { stopped = gesture.Release(main,entry).GetAwaiter().GetResult() == null; }
                catch (InvalidOperationException) { stopped = true; }
                Hover(main,false,"微信直发不可用");
                Require(stopped && gesture.Begin(main,entry,1) == FileHelperGuard.Unavailable &&
                    gesture.Release(main,entry).GetAwaiter().GetResult() == null && chat.EmptyComposer &&
                    ((DockPanel)chat.Content).Children.OfType<ListBox>().Single().Items.Count == 0,
                    "切换到外部同名聊天不可沿用本地直发状态。");
            }
            target = local with { AppName="微信", ProcessName="Weixin", Title="文件传输助手" };
            window.SearchBox.Text = entry.Title;
            var result = FirstArrow(window.SearchResultsList);
            Hover(result,false,"微信直发不可用");
            var previous = window.SearchResultsList.SelectedItem;
            foreach (var routed in new[] { Mouse.PreviewMouseDownEvent, Mouse.PreviewMouseUpEvent })
            {
                var e = new MouseButtonEventArgs(Mouse.PrimaryDevice,1,MouseButton.Left) { RoutedEvent = routed };
                result.RaiseEvent(e);
                Require(e.Handled,"搜索结果的不可用箭头不应穿透到话术。");
            }
            Require(window.NoticeText.Text == FileHelperGuard.Unavailable && !ToolTipService.GetIsEnabled(result) && entry.UsedAt == null
                && ReferenceEquals(previous,window.SearchResultsList.SelectedItem) && chat.EmptyComposer
                && ((DockPanel)chat.Content).Children.OfType<ListBox>().Single().Items.Count == 0,
                "搜索结果误发送、写入草稿、更改选中行或未提示原因。");
            result.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,1) { RoutedEvent = Mouse.MouseLeaveEvent });
            target = local;
            Hover(result,true,"本地测试会话");
        }
        finally { window.Close(); chat.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    sealed class DraftOnly : IListDraftGuard
    {
        internal readonly List<string> Inputs = new();
        internal bool Focus = true;
        internal int Checks;
        public long GestureEpoch { get; set; }
        public bool ProtectMouseActivation() => Focus;
        public bool QaListGestureAllowed() { Checks++; return Focus; }
        public string? GestureBlock => "未确认输入框";
        public string? ClipboardBlock => null;
        public string AppLabel => "合成微信";
        public bool UsedDirectInput => false;
        public Task<bool> TryFill(string text, bool fromListGesture)
        {
            Require(Focus && fromListGesture,"未沿用有焦点的列表草稿入口。");
            Inputs.Add(text);
            return Task.FromResult(true);
        }
    }

    internal static void WeChatDraftArrow(string root)
    {
        var store = new LibraryStore(Path.Combine(root,"wechat-arrow"));
        var parent = store.Data.Categories[0];
        var direct = store.Data.Entries.First(e=>e.CategoryId==parent.Id);
        var child = new Category { Name="子组", ParentId=parent.Id };
        var nested = store.SaveEntry(new Entry { CategoryId=child.Id, Title="子组样例",
            Parts=new() { new(){Text="测试甲🙂"},new(){Text="第二段"} } },new[]{child},null);
        var prefs = store.Data.Settings;
        prefs.AutoAttach = true;
        prefs.DirectSend = prefs.SendToWeChatSelf = true; // stale flags may never change the action
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var guard = new DraftOnly();
        var chat = new TargetWindow((IntPtr)17,23,"Weixin","文件传输助手","微信");
        var window = new MainWindow(store,chat,guard);
        try
        {
            Border Arrow(Entry entry)
            {
                window.RootLayout.Measure(new Size(390,700));
                window.RootLayout.Arrange(new Rect(0,0,390,700));
                window.RootLayout.UpdateLayout();
                var row=(ListBoxItem)window.ActiveEntryList.ItemContainerGenerator.ContainerFromItem(entry);
                var arrow=Walk(row).OfType<Border>().Single(b=>b.Name=="QuickSendArrow");
                arrow.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,1) { RoutedEvent=Mouse.MouseEnterEvent });
                Require(arrow.Cursor==Cursors.No && arrow.ToolTip is string tip && tip==FileHelperGuard.Unavailable
                    && arrow.Child is System.Windows.Shapes.Path { IsEnabled: false, IsHitTestVisible: false }
                    && AutomationProperties.GetName(arrow)=="直发不可用","未验收的微信箭头必须明确不可发送。");
                return arrow;
            }
            void Point(Border arrow, RoutedEvent evt, int count=1)
            {
                var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,1,MouseButton.Left) { RoutedEvent=evt };
                if (count!=1) typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(args,count);
                arrow.RaiseEvent(args);
                Require(args.Handled,"微信左箭头事件穿透。");
            }
            void Down(Border arrow,int count=1)=>Point(arrow,Mouse.PreviewMouseDownEvent,count);
            void Up(Border arrow)=>Point(arrow,Mouse.PreviewMouseUpEvent);
            window.ShowSavedEntry(nested.Id);
            var one=Arrow(direct);
            var two=Arrow(nested);
            Require(nested.IsNestedInList && !direct.IsNestedInList && guard.Checks==0,"层级错误或悬停获取了凭据。");
            window.BuildEntryMenu();
            Require(window.SendButton.Visibility==Visibility.Collapsed &&
                !window.EntryList.ContextMenu.Items.OfType<MenuItem>().Any(i=>i.Header?.ToString()?.Contains("发送")==true),
                "微信菜单不应提供直接发送。");
            Down(one); Up(one); Up(one); Down(one,2); Up(one);
            Down(two); Up(two); Down(one); Up(two);
            window.SearchBox.Text=nested.Title;
            var hit=Arrow(nested);
            Down(hit); Up(hit);
            window.SearchBox.Text="";
            var file = store.SaveEntry(new Entry { CategoryId=parent.Id, Title="附件测试",
                Parts=new() { new(){Kind="file", Name="不存在的测试资料.pdf", Asset="missing.pdf"} } },Array.Empty<Category>(),null);
            window.ShowSavedEntry(file.Id);
            window.FillFromList().GetAwaiter().GetResult();
            Require(window.NoticeText.Text.Contains("未改剪贴板") && file.UsedAt==null,
                "未验收的文件草稿不能复制、尝试打开文件或计为已使用。");
            Require(guard.Inputs.Count==0 && guard.Checks==0 && direct.UsedAt==null && nested.UsedAt==null,
                "未验收微信左箭头不能退化为填入，也不能发送。");
        }
        finally { window.Close(); Application.Current.ShutdownMode=shutdown; }
    }

    internal static void Guards()
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var chat = new TestChatWindow();
        try
        {
            var target = BindHidden(chat);
            var bound = target;
            var history = ((DockPanel)chat.Content).Children.OfType<ListBox>().Single();
            var input = ((DockPanel)chat.Content).Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<TextBox>()).Single();
            var arrow = new object();
            var phrase = new Entry { Title="话术", Parts = new() { new() { Text="测试正文" } } };
            var data = new Library { Entries = new() { phrase } };
            bool focused = true;
            long now = 1;
            var gesture = new QuickSendGesture(() => bound,() => data,_ => focused,() => now);
            void Start() {
                var block = gesture.Begin(arrow,phrase,1);
                Require(block == null,"合成会话未就绪。" + block);
            }
            void Blocked(object? anchor=null, Entry? row=null)
            {
                bool rejected;
                try { rejected = gesture.Release(anchor ?? arrow,row ?? phrase).GetAwaiter().GetResult() == null; }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected && history.Items.Count == 0,"不安全的发送未被拦截。");
            }

            Require(gesture.Begin(arrow,phrase,1) != null,"设置未开启却允许发送。");
            data.Settings.DirectSend = true;
            bound = target with { AppName="微信",ProcessName="Weixin",Title="文件传输助手" };
            Require(gesture.Begin(arrow,phrase,1) != null,"仅凭名称就确认了外部收件人。");
            bound = target;
            input.Text="已有草稿";
            Require(gesture.Begin(arrow,phrase,1) != null && input.Text == "已有草稿","原草稿被覆盖。");
            input.Clear();
            phrase.Parts.Add(new ContentPart { Kind="image",Name="附件.png" });
            Require(gesture.Begin(arrow,phrase,1) != null,"图文话术被截断为纯文字发送。");
            phrase.Parts.RemoveAt(1);
            Start(); Blocked(new object());
            Start(); Blocked(row:LibraryStore.Clone(phrase));
            Start(); bound=target with {}; Blocked(); bound=target;
            Start(); now += 1201; Blocked();
            Start(); focused=false; Blocked(); focused=true;
            Start(); data.Settings.DirectSend=false; Blocked(); data.Settings.DirectSend=true;
            Start(); phrase.Parts[0].Text="话术修改"; Blocked();
            Start(); phrase.DeletedAt=DateTime.Now; Blocked(); phrase.DeletedAt=null;
            Start(); input.Text="其他草稿"; input.Clear(); Blocked();
            Require(chat.EmptyComposer,"失效操作写入了草稿。");

            // Simulate an edit from a WPF TextChanged listener between write and send.
            input.TextChanged += (_,_) => { if (input.Text == phrase.PlainText) input.Text += "!"; };
            Start(); Blocked(); Blocked();
            Require(input.Text == phrase.PlainText+"!" && history.Items.Count == 0,"载荷变化后不应发送或重试。");
            input.Clear();
            Start();
            var files = new DataObject(DataFormats.FileDrop,new[] { "合成附件.txt" });
            input.RaiseEvent(new DataObjectPastingEventArgs(files,false,DataFormats.FileDrop));
            Blocked();
            Require(chat.HasPendingAttachments && input.Text == "" && gesture.Begin(arrow,phrase,1) != null,
                "已有附件或按下后新增附件不应被发送。");
        }
        finally { chat.Close(); Application.Current.ShutdownMode = shutdown; }
    }
}
