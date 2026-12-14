using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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

    static void WithWindow(string root, Action<MainWindow,LibraryStore> check)
    {
        var store = new LibraryStore(root);
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try { check(window,store); }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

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
    });

    internal static void GroupsAndMenus(string root) => WithWindow(Path.Combine(root,"sidebar-groups"),(window,store) => {
        var menu = window.BuildMainMenu();
        var commands = menu.Items.OfType<MenuItem>().ToArray();
        Require(commands.Select(i=>i.Header).SequenceEqual(new[] { "主题风格","快捷键","导入","导出","管理分类","回收站" }),
            "主菜单项目错误。");
        var green = menu.Background;
        var clay = commands[0].Items.OfType<MenuItem>().Single(c=>Equals(c.Header,"玻璃黏土"));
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
    });

    internal static void Tray(string root) => WithWindow(Path.Combine(root,"sidebar-tray"),(window,store) => {
        using var icon = MainWindow.LoadTrayImage();
        using var commands = window.BuildTrayCommands();
        Require(icon.Width >= 16 && icon.Height >= 16 && commands.Items.Count == 3 &&
            commands.Items[0].Text == "打开快捷小助手" && commands.Items[2].Text == "退出快捷小助手",
            "托盘没有使用完整的图标、打开与退出菜单。");
    });
}
