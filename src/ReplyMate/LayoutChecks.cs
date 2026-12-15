using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReplyMate;
public static class LayoutChecks
{
    public static void CheckLargeEntryList(LibraryStore store, int expectedCount, string searchTerm, string expectedId)
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try
        {
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(366, 700));
            root.Arrange(new Rect(0, 0, 366, 700));
            root.UpdateLayout();
            var list = (ListBox)window.FindName("EntryList");
            int displayedRows = Enumerable.Range(0, list.Items.Count).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) != null);
            if (list.Items.Count != expectedCount || displayedRows == 0 || displayedRows >= expectedCount / 4)
                throw new InvalidOperationException($"列表共有 {list.Items.Count} 项却生成了 {displayedRows} 行界面控件。");

            if (ScrollViewer.GetVerticalScrollBarVisibility(list) != ScrollBarVisibility.Hidden ||
                ScrollViewer.GetVerticalScrollBarVisibility(window.SearchResultsList) != ScrollBarVisibility.Auto)
                throw new InvalidOperationException("Only the main list should hide its scrollbar.");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var glyph = Descendants(row).OfType<System.Windows.Shapes.Path>().Single(p => p.Name == "SpeechRowGlyph");
            if (glyph.Data == null || glyph.Data.Bounds.IsEmpty || glyph.ActualWidth <= 0)
                throw new InvalidOperationException("Plain-text book glyph did not render as a vector.");
            var scroll = Descendants(list).OfType<ScrollViewer>().First();
            scroll.ScrollToEnd();
            root.UpdateLayout();
            if (scroll.VerticalOffset <= 0)
                throw new InvalidOperationException("The main list no longer scrolls.");
            scroll.ScrollToHome();
            root.UpdateLayout();
            var search = (TextBox)window.FindName("SearchBox");
            search.Text = searchTerm;
            var matches = window.SearchResultsList;
            if (!window.ShowingResults || list.Items.Count != expectedCount || matches.Items.Count != 1 ||
                matches.Items[0] is not Entry entry || entry.Id != expectedId)
                throw new InvalidOperationException("搜索浮层未能按正文末尾筛选，或替换了原列表。");
            search.Clear();
            if (list.Items.Count != expectedCount) throw new InvalidOperationException("清空搜索后没有恢复全列表。");
        }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    public static void CheckCategoryRail(LibraryStore store)
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try
        {
            var rail = (Panel)window.FindName("CategoryRail");
            var picker = (ComboBox)window.FindName("CategoryFilter");
            var entries = (ListBox)window.FindName("EntryList");
            var tabs = rail.Children.OfType<ToggleButton>().ToArray();
            var top = store.Data.Categories.First(c => c.ParentId == null);
            var tab = tabs.Single(t => Equals(t.Tag, top.Id));
            if (tabs.Length > 10 || tabs.Any(t => Equals(t.Tag,"all")) || tabs[0].IsChecked != true || !Equals(picker.SelectedValue, top.Id))
                throw new InvalidOperationException("快捷分类初始状态不正确。");
            tab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if (!Equals(picker.SelectedValue, top.Id) || tab.IsChecked != true ||
                entries.Items.Count != store.Query(top.Id, "all", "").Count())
                throw new InvalidOperationException("快捷分类与筛选结果没有同步。");
            picker.SelectedValue = "all";
            if (tabs.Any(t => t.IsChecked == true))
                throw new InvalidOperationException("下拉筛选没有同步到快捷分类。");
        }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    public static void CheckFillWithoutTarget(LibraryStore store)
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try
        {
            var list = (ListBox)window.FindName("EntryList");
            list.SelectedIndex = 0;
            var strip = (Border)window.FindName("TargetBar");
            var preview = (Border)window.FindName("PreviewBox");
            if (strip.Visibility != Visibility.Collapsed || preview.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("主界面默认不应展开设置或预览。");
            window.FillFromList().GetAwaiter().GetResult();
            if (strip.Visibility != Visibility.Visible || ((Button)window.FindName("PasteButton")).IsEnabled ||
                ((Button)window.FindName("SendButton")).IsEnabled)
                throw new InvalidOperationException("未绑定时双击应仅提示绑定，不能填入或发送。");
        }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    public static void CheckMenuTargets(LibraryStore store)
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try
        {
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(390, 700));
            root.Arrange(new Rect(0, 0, 390, 700)); root.UpdateLayout();
            var list = (ListBox)window.FindName("EntryList");
            var popup = list.ContextMenu;
            list.SelectedIndex = 0;
            window.BuildEntryMenu();
            if (!ReferenceEquals(list.ContextMenu, popup) || !popup.Items.OfType<MenuItem>().Any(m => Equals(m.Header,"编辑")))
                throw new InvalidOperationException("首次打开时未更新已附加的菜单。");
            var nextRow = list.ItemContainerGenerator.ContainerFromIndex(1) as ListBoxItem ??
                throw new InvalidOperationException("找不到测试列表行。");
            window.SelectEntryMenuTarget(nextRow);
            if (list.SelectedIndex != 1) throw new InvalidOperationException("未切换到实际右击的资料。");
            window.SelectEntryMenuTarget(list);
            window.BuildEntryMenu();
            if (list.SelectedIndex != -1 || !popup.Items.OfType<MenuItem>().Select(m=>m.Header?.ToString()).SequenceEqual(new[]{"新增话术","新增二级分类"}))
                throw new InvalidOperationException("空白处右击不应显示上一条的危险操作。");
        }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    public static void CheckSavedEntryNavigation(LibraryStore store, string rootPath)
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try
        {
            var list = (ListBox)window.FindName("EntryList");
            var filter = (ComboBox)window.FindName("TypeFilter");
            var fileTab = (Button)window.FindName("FileTab");
            var textTab = (Button)window.FindName("TextTab");
            var imageTab = (Button)window.FindName("ImageTab");
            // A theme supplies its own brush instance. Validate selected-tab color,
            // not reference identity with a framework singleton.
            var selectedTabBrush = ThemeResources.BrushFor(window, "SelectedTabPaper");
            bool IsSelectedTab(Button tab) => (tab.Background, selectedTabBrush) is (SolidColorBrush actual, SolidColorBrush expected)
                ? actual.Color == expected.Color
                : Equals(tab.Background, selectedTabBrush);
            var search = (TextBox)window.FindName("SearchBox");
            var filePath = Path.Combine(rootPath, "样例说明.txt");
            File.WriteAllText(filePath, "仅用于附件验收");
            var asset = store.ImportAsset(filePath, "file");
            var item = store.SaveEntry(new Entry { Title="附件测试", CategoryId=store.Data.Categories[0].Id, Parts=new(){asset} }, Array.Empty<Category>(), null);
            imageTab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            search.Text = "不应遮住新保存的条目";
            window.ShowSavedEntry(item.Id);
            if (((Entry?)list.SelectedItem)?.Id != item.Id || search.Text.Length != 0 || filter.SelectedIndex != 0 ||
                !IsSelectedTab(textTab) || fileTab.Visibility!=Visibility.Collapsed || imageTab.Visibility!=Visibility.Collapsed)
                throw new InvalidOperationException("保存纯附件后没有在统一话术列表选中，或独立标签仍显示。");
            window.BuildEntryMenu();
            if (!list.ContextMenu.Items.OfType<MenuItem>().Any(m=>Equals(m.Header, "复制内容到剪贴板")))
                throw new InvalidOperationException("纯文件缺少复制本体的入口。");
            item.Parts = new() { new ContentPart {Text="一段已保存文字\n可被底部搜索找到"} };
            item = store.SaveEntry(item, Array.Empty<Category>(), null);
            window.ShowSavedEntry(item.Id);
            if (((Entry?)list.SelectedItem)?.Id != item.Id || filter.SelectedIndex != 0 || !IsSelectedTab(textTab))
                throw new InvalidOperationException("从文件转为纯文字后列表与页签没有同步。");

            search.Text = "底部搜索找到";
            if (!window.ShowingResults || window.SearchResultsList.Items.Count != 1 ||
                ((Entry)window.SearchResultsList.Items[0]).Id != item.Id)
                throw new InvalidOperationException("底部搜索未命中新保存的正文。");
        }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }

    public static void CheckInlineComposer(LibraryStore store)
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var editor = new EntryEditor(store,null,store.Data.Categories[0].Id);
        var root = (FrameworkElement)editor.Content;
        RichTextBox? box = null;
        try
        {
            root.Measure(new Size(602,620)); root.Arrange(new Rect(0,0,602,620)); root.UpdateLayout();
            box = Descendants(root).OfType<RichTextBox>().Single();
            editor.InsertInline("你好世界");
            var run = (System.Windows.Documents.Run)((System.Windows.Documents.Paragraph)box.Document.Blocks.FirstBlock).Inlines.FirstInline;
            var middle = run.ContentStart.GetPositionAtOffset(2)!;
            box.Selection.Select(middle,middle); editor.InsertInline("🙂");
            if (!new System.Windows.Documents.TextRange(box.Document.ContentStart,box.Document.ContentEnd).Text.StartsWith("你好🙂世界"))
                throw new InvalidOperationException("表情未插在当前光标。");
            box.CaretPosition = box.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward);
            editor.InsertInline("\n下一段");
            var blue = Descendants(root).OfType<Button>().Single(b => Equals(b.ToolTip,"蓝色"));
            blue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!Equals(blue.Content,"✓")) throw new InvalidOperationException("色板未显示选中颜色。");
            var save = Descendants(root).OfType<Button>().Single(b => Equals(b.Content,"保存并继续新增"));
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (editor.SavedId != null || !new System.Windows.Documents.TextRange(box.Document.ContentStart,box.Document.ContentEnd).Text.Contains("下一段"))
                throw new InvalidOperationException("空标题未被拦截，或验证失败导致正文丢失。");
            Descendants(root).OfType<TextBox>().Single(b => b.Tag == null).Text = "表情与分段";
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var entry = store.Data.Entries.SingleOrDefault(e => e.Id == editor.SavedId);
            if (entry == null || entry.PlainText.Replace("\r\n","\n") != "你好🙂世界\n下一段")
                throw new InvalidOperationException("保存后正文或分段内容不一致。");
            if (new LibraryStore(store.Root).Data.Entries.Single(e => e.Id == entry.Id).TitleColor != "blue" || Equals(blue.Content,"✓"))
                throw new InvalidOperationException("标题色未保存，或连续新增未恢复默认色。");
            editor.Close();
        }
        finally
        {
            // Do not trigger an unsaved-draft message in a failed, unshown test window.
            Application.Current.ShutdownMode = shutdown;
        }
    }
    public static void CheckContinuousInsertion(LibraryStore store)
    {
        var original = store.Query("all", "all", "").ToArray();
        var anchor = original[0];
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var editor = new EntryEditor(store, null, anchor.CategoryId, anchor.Id);
        var root = (FrameworkElement)editor.Content;
        bool finished = false;
        try
        {
            void SaveAnother(string body)
            {
                root.Measure(new Size(636, 680));
                root.Arrange(new Rect(0, 0, 636, 680));
                root.UpdateLayout();
                var save = Descendants(root).OfType<Button>().Single(button => Equals(button.Content, "保存并继续新增"));
                editor.InsertInline(body);
                Descendants(root).OfType<TextBox>().Single(box => box.Tag == null).Text = body;
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (editor.SavedId == null || store.Data.Entries.Single(e => e.Id == editor.SavedId).PlainText != body)
                    throw new InvalidOperationException("连续新增没有保存当前文字。");
            }

            SaveAnother("第一条连续新增");
            SaveAnother("第二条连续新增");
            finished = true;
            var reopened = new LibraryStore(store.Root).Query("all", "all", "").ToArray();
            if (reopened.Length != original.Length + 2 || reopened[0].Id != anchor.Id ||
                reopened[1].Title != "第一条连续新增" || reopened[2].Title != "第二条连续新增" ||
                reopened[1].CategoryId != anchor.CategoryId || reopened[2].CategoryId != anchor.CategoryId ||
                !reopened.Skip(3).Select(e => e.Id).SequenceEqual(original.Skip(1).Select(e => e.Id)))
                throw new InvalidOperationException("连续新增没有保留分类、插入顺序或其他资料的顺序。");
        }
        finally
        {
            // A failed save may leave an unsaved draft. The unshown test window must not prompt.
            if (finished) editor.Close();
            Application.Current.ShutdownMode = shutdown;
        }
    }

    public static void CheckDialog(Window window, int width, int height, string path, params string[] requiredButtons)
    {
        var shutdown = Application.Current.ShutdownMode; Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            var root = (FrameworkElement)window.Content;
            if (root is Panel panel) panel.Background = window.Background;
            root.Measure(new Size(width,height)); root.Arrange(new Rect(0,0,width,height)); root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); bitmap.Render(root);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using (var file = File.Create(path)) encoder.Save(file);
            foreach (var label in requiredButtons)
            {
                Button? match = null;
                foreach (var child in Descendants(root)) if (child is Button b && (b.Content?.ToString() == label || System.Windows.Automation.AutomationProperties.GetName(b) == label)) { match = b; break; }
                if (match == null || match.ActualWidth < 10 || match.ActualHeight < 10) throw new Exception("缺少可见按钮："+label);
                var box = match.TransformToAncestor(root).TransformBounds(new Rect(0,0,match.ActualWidth,match.ActualHeight));
                if (box.Left < 0 || box.Top < 0 || box.Right > width || box.Bottom > height) throw new Exception("对话框按钮越界："+label);
            }
        }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }
    public static void CheckMain(LibraryStore store, int width, int height, bool selected, string? renderPath = null, string[]? requiredButtons = null)
    {
        var shutdown = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        try
        {
            if (selected)
            {
                ((ComboBox)window.FindName("CategoryFilter")).SelectedValue = "all";
                ((ListBox)window.FindName("EntryList")).SelectedIndex = 0;
                window.SetPreviewVisible(true);
            }
            if (requiredButtons?.Contains("选择窗口") == true)
                ((Border)window.FindName("TargetBar")).Visibility = Visibility.Visible;
            var root = (FrameworkElement)window.Content;
            if (root is Panel panel) panel.Background = window.Background;
            root.Measure(new Size(width,height)); root.Arrange(new Rect(0,0,width,height)); root.UpdateLayout();
            var samplePath = renderPath ?? Path.Combine(store.Root,$"layout-{width}-{height}-{store.Data.Settings.FontSize}.png");
            var sample = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); sample.Render(root);
            var sampleEncoder = new PngBitmapEncoder(); sampleEncoder.Frames.Add(BitmapFrame.Create(sample)); using (var output = File.Create(samplePath)) sampleEncoder.Save(output);
            var visibleButtons = Descendants(root).OfType<Button>().Where(button => button.ActualWidth > 0 && button.ActualHeight > 0 && Included(button, root)).ToArray();
            foreach (var label in requiredButtons ?? Array.Empty<string>())
                if (!visibleButtons.Any(button => Equals(button.Content, label) || Equals(button.ToolTip, label) || System.Windows.Automation.AutomationProperties.GetName(button) == label)) throw new Exception("缺少可见按钮：" + label);
            foreach (var button in visibleButtons)
            {
                var box = button.TransformToAncestor(root).TransformBounds(new Rect(0,0,button.ActualWidth,button.ActualHeight));
                if (box.Left < -1 || box.Top < -1 || box.Right > root.ActualWidth+1 || box.Bottom > root.ActualHeight+1) throw new Exception($"按钮越出界面：{button.Content}；{width}x{height}，位置 {box}");
            }
            var list = (ListBox)window.FindName("EntryList");
            if (list.ActualHeight < 65) throw new Exception($"话术列表太矮：{list.ActualHeight:F1}；窗口 {width}x{height}，字号 {window.FontSize}");
            if (renderPath != null)
            {
                var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); bitmap.Render(root);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(renderPath); encoder.Save(file);
            }
        }
        finally { window.Close(); Application.Current.ShutdownMode = shutdown; }
    }
    static bool Included(DependencyObject item, DependencyObject root)
    {
        while (item != root) { if (item is UIElement e && e.Visibility != Visibility.Visible) return false; item = VisualTreeHelper.GetParent(item); if (item == null) return false; }
        return true;
    }
    static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) { var c = VisualTreeHelper.GetChild(parent,i); yield return c; foreach (var d in Descendants(c)) yield return d; }
    }
}
