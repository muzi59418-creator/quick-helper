using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReplyMate;

// Exercise the actual WPF elements with an isolated synthetic library; no visible window or user clipboard.
internal static class SpeechSidebarChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }
    static IEnumerable<T> Children<T>(DependencyObject parent)
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in Children<T>(child)) yield return descendant;
        }
    }
    static void Render(MainWindow w, string path, int width, int height=610)
    {
        var root = w.RootLayout;
        root.Measure(new Size(width,height));
        root.Arrange(new Rect(0,0,width,height));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path);
        encoder.Save(output);
    }
    static void WithFixture(string path, Action<MainWindow,LibraryStore> run)
    {
        var store = new LibraryStore(path);
        store.Change(d=> { d.Settings.FontSize = 13; d.Settings.Theme = Preferences.WisteriaTheme; });
        var old = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try { run(window, store); }
        finally { window.Close(); Application.Current.ShutdownMode = old; }
    }
    static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static MenuItem Item(ItemsControl p, string name) => p.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,name));

    internal static void Menu(string root) => WithFixture(Path.Combine(root, "b8-menu"), (w, store) => {
        var menu = w.BuildSpeechMenu();
        Check(menu.Items.OfType<MenuItem>().Select(i=>i.Header).SequenceEqual(new[] {"切换分组","管理分类","资料与备份"}), "个人菜单中仍存在低频项。");
        var tools = Item(menu,"资料与备份");
        Check(tools.Items.OfType<MenuItem>().Select(i=>i.Header).SequenceEqual(new[] {
            "导入文字表格（Excel / CSV）", "导出文字表格（CSV）", "完整备份（包含附件）", "从完整备份恢复", "打开资料保存位置"
        }), "资料工具缺失或错误展示测试入口。");
        Check(Item(Item(menu,"切换分组"),"新增分组").IsEnabled,"切换分组菜单缺少新增。");
        store.Change(d=>d.Settings.DirectSend=true);
        bool local=Item(w.BuildSpeechMenu(),"资料与备份").Items.OfType<MenuItem>().Any(i=>Equals(i.Header,"打开本地测试会话") && i.IsEnabled);
        Check(local==!AppEdition.WeChatOnly, "本地测试入口不符合当前版本。");
    });

    internal static void GroupNavigation(string root) => WithFixture(Path.Combine(root,"b8-groups"), (w,store) => {
        var total = store.Data.Entries.Count;
        var startupRows = w.EntryList.Items.Count;
        w.CreateSpeechGroup("  新组  ");
        var group = store.Data.Groups.Single(g=>g.Name == "新组");
        Check(w.EntryList.Items.Count == 0 && w.EmptyState.Text.Contains("分类"),"新分组错误显示本机资料。");
        var dialog = new CategoryDialog(store,group.Id);
        try
        {
            var content = (FrameworkElement)dialog.Content;
            Children<TextBox>(content).Single().Text="新分类";
            Click(Children<Button>(content).Single(b=>Equals(b.Content,"新建")));
        }
        finally { dialog.Close(); }
        var cat = store.Data.Categories.Single(c=>c.GroupId==group.Id);
        var editor = new EntryEditor(store,null,cat.Id);
        try
        {
            var content = (FrameworkElement)editor.Content;
            Check(Children<ComboBox>(content).Any(c=>c.SelectedValue as string==cat.Id && c.Items.Count == 1), "编辑器混入别组分类。");
        }
        finally { editor.Close(); }
        store.SaveEntry(new Entry { Title="组内话术",CategoryId=cat.Id, Parts=new(){ new() { Text="组内示例" } } }, Array.Empty<Category>(), null);
        w.CreateSpeechGroup("专项");
        w.CreateSpeechGroup("很长很长的活动分组用于校验窄窗口");
        Render(w,Path.Combine(root,"b8-narrow.png"),316);
        var selected = w.GroupRail.Children.OfType<Button>().Single(b=>AutomationProperties.GetItemStatus(b)=="当前分组");
        Check(selected.Visibility == Visibility.Visible && selected.ActualWidth>=30 && w.AddGroupButton.ActualWidth>=42, "窄屏丢失当前分组或新增按钮。");
        Check(w.GroupRail.Children.OfType<Button>().Any(b=>b.Visibility==Visibility.Collapsed),"窄屏溢出未折叠。");
        foreach (var width in new[] { 700, 340, 390, 316 })
        {
            w.RootLayout.Measure(new Size(width,610));
            w.RootLayout.Arrange(new Rect(0,0,width,610));
            w.RootLayout.UpdateLayout();
            var tabs = w.GroupRail.Children.OfType<Button>().Where(b=>b.Visibility==Visibility.Visible).ToArray();
            Check(tabs.Contains(selected) && tabs.All(b=>b.TranslatePoint(new Point(b.ActualWidth,0),w.GroupRail).X<=w.GroupRail.ActualWidth+1),
                "缩放后分组被裁切或当前分组不再可见。");
            Check(width<700 || tabs.Length==store.Data.Groups.Count,"放宽后未恢复全部分组。");
        }
        var choices = Item(w.BuildSpeechMenu(),"切换分组");
        Item(choices,"新组").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(w.EntryList.Items.Count==1 && w.EntryList.Items[0] is Entry { Title:"组内话术" }, "菜单切换分组失败。");
        Render(w,Path.Combine(root,"b8-groups.png"),390);
        Check(w.GroupRail.Children.OfType<Button>().Count(b=>b.Visibility==Visibility.Visible)>=2,"常用宽度未展示多个分组。");
        Click(w.TextTab);
        Check(w.EntryList.Items.Count==startupRows,"返回本机话术后资料不符。");
        w.SearchBox.Text="不应跨组";
        Click(w.GroupRail.Children.OfType<Button>().Single(b=>Equals(b.Tag,group.Id)));
        Check(w.SearchBox.Text.Length==0 && w.EntryList.Items.Count==1, "页签未直接切换或保留了上一组搜索。");
        Render(w,Path.Combine(root,"b8-wide.png"),700);
        Check(w.GroupRail.Children.OfType<Button>().All(b=>b.ActualWidth>0 && b.Visibility==Visibility.Visible),"拉宽后分组没有重新展开。");
        foreach (var invalid in new[] {" ", " 新组", "话术", "本机话术", "无效\r\n名称",new string('名',25)})
        {
            try { w.CreateSpeechGroup(invalid); throw new Exception("允许了不正确的分组名："+invalid); }
            catch (InvalidOperationException) { }
        }
        var reopened = new LibraryStore(store.Root);
        Check(reopened.Data.Groups.Count == 4 && reopened.Data.Categories.Single(c=>c.Id==cat.Id).GroupId==group.Id &&
            reopened.Data.Entries.Count==total+1,"重开丢失分组、分类或话术。");
    });

    internal static void Hierarchy(string root) => WithFixture(Path.Combine(root,"b8-hierarchy"), (w,store) => {
        var parent = store.Data.Categories[0];
        var child = new Category { ParentId=parent.Id, Name="二级分类" };
        var entry = store.SaveEntry(new Entry { Title="下级话术", CategoryId=child.Id, Parts=new(){new() { Text="这一行应当有缩进" }} }, new[]{child},null);
        w.ShowSavedEntry(entry.Id);
        Render(w,Path.Combine(root,"b8-hierarchy.png"),390);
        Check(w.FontSize==15 && w.SearchBox.FontSize>=15 && w.BottomSearch.ActualHeight>=38 &&
            w.TopToolbar.ActualHeight>=42 && w.BottomToolbar.ActualHeight>=42 &&
            w.CategoryRail.Children.OfType<ToggleButton>().All(b=>b.ActualHeight>=33 && b.FontSize>=15) &&
            w.AttachToggleButton.ActualWidth>=38, "侧栏字体或可点击范围过小。");
        Check(store.Data.Settings.FontSize==13 && new Preferences { FontSize=13, ExplicitFontSize=true }.SidebarFontSize==13,"修改原始字号或未保留用户选项。");
        Check(w.EntryList.SelectedItem is Entry { IsNestedInList:true } && w.EntryList.Items[0] is SpeechGroupHeader { Expanded:true }, "新建二级话术后未展开父分类。");
        var nested = (ListBoxItem)w.EntryList.ItemContainerGenerator.ContainerFromIndex(1);
        var direct = (ListBoxItem)w.EntryList.ItemContainerGenerator.ContainerFromIndex(2);
        DockPanel Row(ListBoxItem item) => Children<DockPanel>(item).Single(b=>b.Name=="EntryBody");
        Check(nested.ActualHeight>=36 && direct.ActualHeight>=36 && Row(nested).Margin.Left>=20 && Row(direct).Margin.Left==0 &&
            Children<Border>(nested).Any(b=>b.Name=="SubcategoryGuide" && b.Visibility==Visibility.Visible), "二级层级缩进或指引线缺失。");
        var header = (SpeechGroupHeader)w.EntryList.Items[0];
        w.ToggleSubcategory(header);
        Check(w.EntryList.Items[0] is SpeechGroupHeader { Expanded:false } && w.EntryList.Items[1] is Entry {IsNestedInList:false}, "折叠影响了直属话术。");
        w.ToggleSubcategory((SpeechGroupHeader)w.EntryList.Items[0]);
        var beforeSearch = w.EntryList.ItemsSource;
        w.SearchBox.Text = "下级话术";
        Render(w,Path.Combine(root,"search-nested.png"),340);
        Check(ReferenceEquals(beforeSearch,w.EntryList.ItemsSource) && w.EntryList.Items[0] is SpeechGroupHeader {Expanded:true} &&
            w.SearchResultsList.Items.Count==1 && ReferenceEquals(w.SearchResultsList.Items[0],w.EntryList.Items[1]),
            "搜索浮层未找到下级话术或改变了分组。");
        var resultRow=(ListBoxItem)w.SearchResultsList.ItemContainerGenerator.ContainerFromIndex(0);
        Check(!Children<Border>(resultRow).Any(b=>b.Name=="SubcategoryGuide") &&
            Children<TextBlock>(resultRow).Any(b=>b.Name=="ResultNumber" && b.Text=="1."),"搜索浮层未平铺编号。");
        w.SearchBox.Clear();
        w.RootLayout.UpdateLayout();
        Check(w.EntryList.Items[1] is Entry {IsNestedInList:true} &&
            Row((ListBoxItem)w.EntryList.ItemContainerGenerator.ContainerFromIndex(1)).Margin.Left>=20, "清除搜索未恢复缩进。");
        Check(!File.ReadAllText(store.DataFile).Contains("IsNestedInList"),"临时缩进写入资料库。");
    });
}
