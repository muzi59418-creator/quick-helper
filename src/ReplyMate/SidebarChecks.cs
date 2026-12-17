using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReplyMate;

// All fixtures are synthetic; neither the live tray nor the clipboard is used.
internal static class SidebarChecks
{
    static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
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

    static void Render(FrameworkElement element, string path, int width, int height)
    {
        element.Measure(new Size(width,height));
        element.Arrange(new Rect(0,0,width,height));
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    static void WithWindow(string root, Action<MainWindow,LibraryStore> check, string? theme = null)
    {
        var store = new LibraryStore(root);
        if (theme != null) store.Change(d => d.Settings.Theme=theme);
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try { check(window,store); }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    // Use the rendered templates and the actual hit/gesture policy, but
    // never bind to a running IM, the system clipboard or a real chat.
    internal static void FirstTextRows(string root) => WithWindow(Path.Combine(root,"first-text-rows"),(w,store) =>
    {
        store.Change(d=>d.Entries = new() {
            new() {Title="甲",CategoryId=d.Categories[0].Id,Parts=new(){new(){Text="测试文字甲\n第二行"}}},
            new() {Title="乙",CategoryId=d.Categories[0].Id,Parts=new(){new(){Text="测试文字乙\n第二行"}}}
        });
        w.ShowSavedEntry(store.Data.Entries[0].Id);
        var gesture=new WeChatQaGesture();
        foreach (var search in new[]{false,true})
        {
            w.SearchBox.Text=search ? "测试文字乙" : "";
            Render(w.RootLayout,Path.Combine(root,search ? "first-search.png":"first-main.png"),340,600);
            var list=search ? w.SearchResultsList : w.EntryList;
            var entry=store.Data.Entries[search ? 1 : 0];
            Require(ReferenceEquals(list,w.ActiveEntryList),"未使用当前列表。");
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(entry);
            var fill=Walk(row).OfType<Border>().Single(b=>b.Name=="EntryFillZone");
            var hit=MainWindow.RoutedRow(list,fill)?.Content as Entry;
            Require(ReferenceEquals(hit,entry) && MainWindow.IsEntryFillZone(fill) &&
                !MainWindow.IsQuickSendArrow(fill),"未识别实际双击行。");
            var text=WeChatQaSamples.PreviewDraft("fill",hit);
            Require(text==entry.PlainText && WeChatQaClipboard.NeedsPreviewPacket(text!,false) &&
                !gesture.Observe(entry.Id,1) && gesture.Observe(entry.Id,2) && !gesture.Observe(entry.Id,2),
                "双击应仅接受一次已选行的文字。");
            PreviewClipboardChecks.FreshTextBlink(text!);
        }
    });

    internal static void SearchSheet(string root) => WithWindow(Path.Combine(root,"search-sheet"),(w,store) =>
    {
        string[] names = { "签到体验", "咨询", "案例合集", "套餐海报", "解决方案", "精选案例", "邀请函", "创建流程",
            "套餐对比", "互动背景", "互动人数", "小游戏", "设备检查", "会场说明" };
        store.Change(d => {
            d.Entries = names.Select((s,i) => new Entry { Order=i, Title="年会"+s, CategoryId=d.Categories[0].Id,
                TitleColor=i==1?"blue":null,
                Parts=new() { i==3 ? new() {Kind="image",Name="海报.png",Asset="poster.png"} :
                    i==4 ? new() {Kind="file",Name="方案.pdf",Asset="plan.pdf"} :
                    new() {Text="请确认现场参与人数与活动开始时间。"} } }).ToList();
            d.Entries.Add(new Entry { Title="其他内容", CategoryId=d.Categories[0].Id, Parts=new(){new(){Text="其他答复"}} });
        });
        w.ShowSavedEntry(store.Data.Entries[1].Id);
        Render(w.RootLayout,Path.Combine(root,"search-before.png"),340,600);
        var original = w.EntryList.ItemsSource;
        var selected = w.EntryList.SelectedItem;
        var viewport = Walk(w.EntryList).OfType<ScrollViewer>().First();
        var offset = viewport.VerticalOffset;
        var results = w.SearchResultsList;
        w.SearchBox.Text = "年会";
        Render(w.RootLayout,Path.Combine(root,"search-sheet.png"),340,600);
        Require(w.ShowingResults && w.ActiveEntryList == results && results.Items.Count == 10 &&
            results.Items.Cast<Entry>().SequenceEqual(store.Query("all","all","年会").Take(10)) &&
            w.ShowAllSearchResults.Visibility == Visibility.Visible && Equals(w.ShowAllSearchResults.Content,"显示全部（14）"),
            "浮层前十条、相关度或总数不符。");
        Require(ReferenceEquals(original,w.EntryList.ItemsSource) && w.EntryList.Items.Count==15 &&
            ReferenceEquals(selected,w.EntryList.SelectedItem) && viewport.VerticalOffset==offset &&
            w.SearchResultsCard.ActualWidth>280 && w.SearchResultsCard.ActualHeight>300 &&
            w.SearchResultsCard.TranslatePoint(new Point(0,w.SearchResultsCard.ActualHeight),w.RootLayout).Y <=
                w.BottomSearch.TranslatePoint(new Point(0,0),w.RootLayout).Y, "搜索覆盖层改变原列表、遮住输入框或布局错误。");
        var combined = new Entry { Parts = new() { new() { Text = "甲" }, new() { Kind = "image" }, new() { Kind = "file" }, new() { Text = "乙" }, new() { Kind = "image" } } };
        Require(combined.SearchSummary=="【图】 【本地文件】 甲 乙", "Markers must precede the preview without repeated types");
        Require(((Entry)results.Items[3]).SearchSummary=="【图】" &&
            ((Entry)results.Items[4]).SearchSummary=="【本地文件】" &&
            ((Entry)results.Items[3]).SpeechIconGeometry!=((Entry)results.Items[4]).SpeechIconGeometry &&
            ((Entry)results.Items[3]).SpeechIconGeometry!=new Entry { Parts = new() { new() { Text = "https://example.invalid/" } } }.SpeechIconGeometry, "附件类型或摘要标识错误。");
        var row = (ListBoxItem)results.ItemContainerGenerator.ContainerFromIndex(0);
        w.SelectEntryMenuTarget(Walk(row).OfType<TextBlock>().First());
        w.BuildEntryMenu();
        Require(ReferenceEquals(results.SelectedItem,results.Items[0]) && ReferenceEquals(selected,w.EntryList.SelectedItem) &&
            results.ContextMenu.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"编辑")), "命中搜索行却操作了底层旧选择。");
        w.SetPreviewVisible(true);
        Require(w.PreviewTitle.Text==((Entry)results.Items[0]).Title,"预览不是实际搜索行。");
        w.SetPreviewVisible(false);
        w.ShowAllSearchResults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(results.Items.Count==14 && ReferenceEquals(original,w.EntryList.ItemsSource), "显示全部后替换了底层列表。");
        w.SearchBox.Text = "找不到的内容";
        Require(results.Items.Count==0 && w.SearchEmpty.Visibility==Visibility.Visible &&
            w.ShowAllSearchResults.Visibility==Visibility.Collapsed && results.SelectedItem==null, "空搜索仍保留旧话术或总数。");
        w.SearchBox.Text = "年会";
        Require(results.Items.Count==10, "新查询没有恢复前十条。");
        w.CloseSearchResults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!w.ShowingResults && w.SearchBox.Text=="" && w.ActiveEntryList==w.EntryList &&
            ReferenceEquals(original,w.EntryList.ItemsSource) && ReferenceEquals(selected,w.EntryList.SelectedItem) &&
            viewport.VerticalOffset==offset, "关闭搜索未保留原分类、选择和位置。");
        w.SearchBox.Text="年会";
        w.SearchEye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!w.ShowingResults && w.BottomSearch.Visibility==Visibility.Collapsed && results.Items.Count==0, "隐藏搜索后残留浮层。");
        w.SearchEye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(w.BottomSearch.Visibility==Visibility.Visible && Walk(w.BottomToolbar).OfType<Button>().Count(b=>b.Visibility==Visibility.Visible)==3 &&
            Walk(w.BottomToolbar).OfType<Button>().All(b=>!Equals(b.Content,"\uE8A7")), "底部工具栏保留了多余贴靠设置键。");
    },Preferences.WisteriaTheme);

    internal static void GroupSearch(string root) => WithWindow(Path.Combine(root,"group-search"),(w,store) =>
    {
        const string keyword = "年会报价";
        var sales = new SpeechGroup { Name="活动销售" };
        var empty = new SpeechGroup { Name="空组" };
        var first = new Category { Name="接待", GroupId=sales.Id };
        var second = new Category { Name="产品", GroupId=sales.Id };
        var left = new Category { Name="附件", ParentId=first.Id };
        var right = new Category { Name="附件", ParentId=second.Id };
        var other = new Category { Name=first.Name, GroupId=store.Data.Groups[0].Id };
        Entry Row(Category category, int order) => new() { CategoryId=category.Id, Order=order, Title=keyword,
            Parts=new() { new() { Text="答复 " + order } } };
        var local = Row(store.Data.Categories[0],0);
        var direct = Row(first,1);
        var nested = Row(left,2);
        var sibling = Row(second,3);
        var cousin = Row(right,4);
        cousin.Title = "附件说明";
        cousin.Parts = new() { new() { Kind="image", Name=keyword+".png", Asset="example.png" } };
        var removed = Row(second,5);
        removed.DeletedAt = DateTime.Now;
        store.Change(d => {
            d.Groups.AddRange(new[] { sales, empty });
            d.Categories.AddRange(new[] { first, second, left, right, other });
            d.Entries = new() { local, direct, nested, sibling, cousin, removed, Row(other,6) };
        });
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void SwitchTo(SpeechGroup group) => Click(w.GroupRail.Children.OfType<Button>().Single(b=>Equals(b.Tag,group.Id)));
        void Expect(params Entry[] hits) => Require(w.ShowingResults && w.ActiveEntryList==w.SearchResultsList &&
            w.SearchResultsList.Items.Cast<Entry>().SequenceEqual(hits), "搜索结果漏掉本组话术或混入其他分组、回收站。");
        w.ShowSavedEntry(direct.Id);
        var original = w.EntryList.ItemsSource;
        w.SearchBox.Text = keyword;
        Expect(direct,nested,sibling,cousin);
        Render(w.RootLayout,Path.Combine(root,"search-group.png"),340,600);
        Require(ReferenceEquals(original,w.EntryList.ItemsSource) && w.EntryList.Items[0] is SpeechGroupHeader { Expanded:false }
            && ReferenceEquals(w.EntryList.SelectedItem,direct) && cousin.SearchSummary=="【图】" &&
            Walk(w.SearchResultsList).OfType<TextBlock>().Any(t=>t.Name=="ResultNumber" && t.Text=="4."),
            "跨分类搜索改变了底层折叠、选择或结果编号。");
        w.CategoryFilter.SelectedValue = right.Id;
        Expect(direct,nested,sibling,cousin);
        w.SearchBox.Text = "产品 附件";
        Expect(cousin);
        w.CategoryFilter.SelectedValue = "trash";
        w.SearchBox.Text = keyword;
        Expect(removed);
        w.CategoryFilter.SelectedValue = second.Id;
        Expect(direct,nested,sibling,cousin);
        Click(w.SearchEye);
        Click(w.SearchEye);
        Require(store.Data.Settings.SearchHistory.SequenceEqual(new[] {keyword}),"搜索记录丢失。");
        w.SearchBox.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
            { RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent });
        w.RootLayout.UpdateLayout();
        Click(Walk(w.HistoryCard).OfType<Button>().Single(b=>Equals(b.Content,keyword)));
        Expect(direct,nested,sibling,cousin);
        Click(w.TextTab);
        Require(!w.ShowingResults && w.SearchBox.Text.Length==0,"换组后残留旧结果。");
        w.SearchBox.Text = keyword;
        Expect(local);
        SwitchTo(empty);
        w.SearchBox.Text = keyword;
        Expect();
        SwitchTo(sales);
        w.SearchBox.Text = keyword;
        Expect(direct,nested,sibling,cousin);
    });

    internal static void PromptThemes(string root) => WithWindow(Path.Combine(root,"prompt-theme"),(w,store) =>
    {
        foreach (var option in Preferences.Themes)
        {
            ThemeResources.ApplyMain(w, option.Id);
            var prompt = new ThemedPrompt(w,"删除分组「活动服务」？组内分类和话术会移回本机话术，不删除内容。","删除分组","确认删除");
            try
            {
                prompt.ApplyDialogFrame();
                prompt.ApplyTemplate();
                var surface = (FrameworkElement)VisualTreeHelper.GetChild(prompt,0);
                Render(surface,Path.Combine(root,"prompt-"+option.Id+".png"),362,180);
                var buttons = Walk(surface).OfType<Button>().ToArray();
                var cancel = buttons.Single(b=>Equals(b.Content,"取消"));
                var confirm = buttons.Single(b=>Equals(b.Content,"确认删除"));
                var caption = Walk(surface).OfType<DockPanel>().Single(p=>p.Name=="DialogTitleBar");
                Require(Equals(prompt.FindResource(ThemeResources.ThemeKey),option.Id) &&
                    Equals(caption.Background,prompt.FindResource("PanelBar")) &&
                    Equals(confirm.Background,prompt.FindResource("PrimaryFill")) &&
                    Equals(cancel.Background,prompt.FindResource("SelectedTabPaper")) &&
                    cancel.IsDefault && cancel.IsCancel && !confirm.IsDefault && !confirm.IsCancel &&
                    !prompt.DialogResult.HasValue, "删除分组的主题或取消保护错误："+option.Name);
            }
            finally { prompt.Close(); }
        }
    });

    internal static void Layout(string root) => WithWindow(Path.Combine(root,"sidebar-fixture"),(window,store) => {
        window.ConfirmTrialChat.Content = "确认微信草稿";
        window.ConfirmTrialChat.Visibility = Visibility.Visible;
        window.EntryList.SelectedIndex = 0;
        Render(window.RootLayout,Path.Combine(root,"sidebar-green.png"),340,600);
        Require(window.TopToolbar.ActualHeight >= 34 && window.BottomToolbar.ActualHeight >= 34, "上下工具栏高度不足。");
        Require(window.ConfirmTrialChat.ActualWidth >= 80 && window.ConfirmTrialChat.ActualHeight >= 23, "草稿确认入口不可用。");
        Require(window.FindName("LocalScope") == null && window.FindName("ScopePicker") == null &&
            window.FindName("StatusLabel") == null, "仍有分组页签或底部状态栏。");
        Require(window.EntryActionLayer.Visibility == Visibility.Collapsed && window.PartsPreview.Children.Count == 0,
            "普通选中显示了固定预览或提前加载了附件。");
        var row = (ListBoxItem)window.EntryList.ItemContainerGenerator.ContainerFromIndex(0);
        var arrow = Walk(row).OfType<System.Windows.Shapes.Path>().Single(p => p.Name == "HoverArrow");
        Require(arrow.Visibility == Visibility.Hidden && arrow.ActualWidth > 0, "悬停箭头未预留空间。");
        double listHeight = window.EntryList.ActualHeight;
        window.SetPreviewVisible(true);
        window.RootLayout.UpdateLayout();
        Require(window.EntryActionLayer.Visibility == Visibility.Visible && window.EntryList.ActualHeight == listHeight,
            "手动分段操作覆盖层挤占话术列表。");
        window.EntryList.SelectedIndex = 1;
        Require(window.EntryActionLayer.Visibility == Visibility.Collapsed, "切换话术后仍显示前一条分段内容。");
        var example = new Entry { Title="会场介绍",TitleColor="#103251",Parts=new() {
            new ContentPart { Text="本地测试预览，不会发送。" }, new ContentPart { Kind="file", Name="流程.xlsx" }
        }};
        var card = window.CreateHoverCard(example);
        Require(Walk(card.Child is ScrollViewer scroll ? (StackPanel)scroll.Content : card).OfType<TextBlock>()
            .Any(t=>t.Text.Contains("流程.xlsx",StringComparison.Ordinal)), "悬停预览缺少附件。");
        Require(Equals(SpeechTitleBrush.For(example.TitleColor,true),Brushes.White) &&
            ((SolidColorBrush)SpeechTitleBrush.For(example.TitleColor,false)).Color.ToString() == "#FF103251",
            "自定义颜色或对比文字错误。");
        window.ShowActionNotice("未确认输入框，未填入、未发送。");
        Require(window.ActionNotice.Visibility == Visibility.Visible && !window.ActionNotice.IsHitTestVisible &&
            window.NoticeText.Text.Contains("未发送",StringComparison.Ordinal), "错误提示缺失或拦截输入。");
        window.ClearActionNotice();
        Require(window.ActionNotice.Visibility == Visibility.Collapsed && window.NoticeText.Text == "", "状态未清空。");
    }, Preferences.ForestTheme);

    internal static void GroupsAndMenus(string root) => WithWindow(Path.Combine(root,"sidebar-groups"),(window,store) => {
        var menu = window.BuildMainMenu();
        var commands = menu.Items.OfType<MenuItem>().ToArray();
        Require(commands.Select(i=>i.Header).SequenceEqual(new[] { "主题风格","快捷键","导入","导出","管理分类","回收站" }),
            "主菜单项目错误。");
        var green = menu.Background;
        var clay = commands[0].Items.OfType<MenuItem>().Single(c=>
            Equals(c.Header, Preferences.Themes.Single(t=>t.Id==Preferences.WisteriaTheme).Name));
        clay.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu = window.BuildMainMenu();
        Render(window.RootLayout,Path.Combine(root,"sidebar-clay.png"),390,700);
        Require(!Equals(green,menu.Background) && Equals(menu.Background,window.FindResource("MenuPaper")) &&
                Equals(window.CreateHoverCard(store.Data.Entries.First()).Background,menu.Background),
            "主菜单、悬停预览未随主题切换。");
        var initial = window.EntryList.Items.Count;
        var group = store.Data.Groups.First();
        store.Change(d => {
            var category = new Category { Name="专项", GroupId=group.Id };
            d.Categories.Add(category);
            d.Entries.Add(new Entry { CategoryId=category.Id, Title="分组测试", Parts=new(){new ContentPart {Text="合成内容"}} });
        });
        var testing = new ContextMenu();
        window.AddGroupChoices(testing);
        var choices = ((MenuItem)testing.Items[0]).Items.OfType<MenuItem>().ToArray();
        choices.Single(c=>Equals(c.Header,group.Name)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(window.EntryList.Items.Count == 1 && window.EntryList.Items[0] is Entry { Title:"分组测试" }, "隐藏分组标签后无法切换到分组。");
        choices[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(window.EntryList.Items.Count == initial, "未能回到本机话术。");
    }, Preferences.ForestTheme);

    internal static void Tray(string root) => WithWindow(Path.Combine(root,"sidebar-tray"),(window,store) => {
        using var icon = MainWindow.LoadTrayImage();
        using var commands = window.BuildTrayCommands();
        var about=new SettingsDialog(store,initialPage:"关于");
        try
        {
            Require(!window.ShowInTaskbar && about.ShowInTaskbar,
                "主窗口只保留系统托盘入口，设置窗口应保留任务栏入口。");
            var content=(FrameworkElement)about.Content;
            content.Measure(new Size(588,594));
            content.Arrange(new Rect(0,0,588,594));
            content.UpdateLayout();
            Require(window.Title=="回复小精灵" && MainWindow.TrayTooltip=="回复小精灵 "+MainWindow.TrayVersion &&
                Walk(content).OfType<TextBlock>().Any(t=>t.Text=="回复小精灵"),
                "窗口、托盘和设置关于页应使用同一产品名称。");
            var labels=Walk(content).OfType<TextBlock>().Where(t=>t.Text.StartsWith("版本 ",StringComparison.Ordinal)).ToArray();
            var productVersion=System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductVersion?.Split('+')[0];
            Require(labels.Length==1 && labels[0].ActualHeight>0 && labels[0].Text==MainWindow.TrayVersionLabel &&
                labels[0].Text=="版本 "+productVersion, "设置关于页与托盘应显示同一完整发行版本（含预览序号，不含构建后缀）。");
        }
        finally { about.Close(); }
        Require(icon.Width >= 16 && icon.Height >= 16 && commands.Items.Count == 6 &&
            commands.Items[0] is System.Windows.Forms.ToolStripLabel info &&
            info.Text == MainWindow.TrayVersionLabel && !info.IsLink &&
            MainWindow.TrayVersion.Length > 0 && MainWindow.TrayTooltip.Length <= 63 &&
            MainWindow.TrayTooltip.EndsWith(MainWindow.TrayVersion,StringComparison.Ordinal) &&
            commands.Items[2].Text == "打开回复小精灵" && commands.Items[3].Text == "检查更新" &&
            commands.Items[5].Text == "退出回复小精灵",
            "托盘应提供构建版本、打开、检查更新与退出菜单。");
    });
}
