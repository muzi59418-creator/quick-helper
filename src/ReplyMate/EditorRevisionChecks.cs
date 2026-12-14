using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReplyMate;

// Unshown WPF windows, test library and in-memory DataObjects only. No system clipboard or chats.
internal static class EditorRevisionChecks
{
    static void Require(bool value, string why)
    {
        if (!value) throw new InvalidOperationException(why);
    }

    static IEnumerable<FrameworkElement> Controls(DependencyObject node)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is FrameworkElement element) yield return element;
            foreach (var nested in Controls(child)) yield return nested;
        }
    }

    static FrameworkElement Arrange(Window editor, double width = 600, double height = 620)
    {
        var frame = (FrameworkElement)editor.Content;
        frame.Measure(new Size(width, height)); frame.Arrange(new Rect(0,0,width,height)); frame.UpdateLayout();
        return frame;
    }

    static void WithWindows(Action action)
    {
        var previous = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try { action(); }
        finally { Application.Current.ShutdownMode = previous; }
    }

    internal static void ColorsAndLayout(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root,"revision-colors"));
        Require(ReplyTitleColors.Options.Skip(1).Select(x => x.Name).SequenceEqual(
            new[] {"红色","橙色","黄色","绿色","青色","蓝色","紫色"}), "彩虹顺序错误");
        Require(ReplyTitleColors.BackgroundHex("brown") == "#C99566" &&
                ReplyTitleColors.BackgroundHex("unknown") == null &&
                ReplyTitleColors.Normalize("#123XYZ") == "" &&
                ReplyTitleColors.Normalize("#1177ffaa") == "", "兼容色或自定义颜色校验错误");
        foreach (bool newItem in new[] {true,false})
        {
            var old = new Entry { Title = "旧标题", TitleColor = "rose", Tags = "旧标记", Favorite = true,
                CategoryId = store.Data.Categories[0].Id, Parts = new() {new() {Text = "旧正文"}} };
            if (!newItem) store.SaveEntry(old,Array.Empty<Category>(),null);
            var editor = new EntryEditor(store, newItem ? null : old,old.CategoryId);
            var frame = Arrange(editor,editor.MinWidth,editor.MinHeight);
            var all = Controls(frame).ToList();
            var labels = all.OfType<TextBlock>().Select(b => b.Text).ToArray();
            Require(!labels.Any(s => s.Contains("可不填") || s.Contains("标签") || s.Contains("个人话术") || s.Contains("仅保存在本机"))
                && (!newItem || (labels.Contains("一级分类") && labels.Contains("二级分类"))), "标题、分类或多余字段错误");
            var buttons = all.OfType<Button>().ToList();
            Require(!buttons.Any(b => b.Content is "文字" or "粘贴图片"), "不能显示旧按钮");
            var input = all.OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "话术标题");
            Require(AutomationProperties.GetIsRequiredForForm(input),"标题应为必填");
            var color = buttons.Single(b => Equals(b.ToolTip,"自定义颜色"));
            var titleBounds = input.TransformToAncestor(frame).TransformBounds(new Rect(input.RenderSize));
            var chipBounds = color.TransformToAncestor(frame).TransformBounds(new Rect(color.RenderSize));
            Require(titleBounds.Right < chipBounds.Left && titleBounds.Top <= chipBounds.Top &&
                    titleBounds.Bottom >= chipBounds.Bottom && chipBounds.Right <= editor.MinWidth, "色块未对齐标题框右侧");
            input.Text = "自定义色";
            var text = all.OfType<TextBox>().Single(t => t.Tag is ContentPart);
            text.Text = "彩虹测试";
            editor.SetTitleColor("#ec1Dab");
            Require(Equals(color.Content, "✓"), "自定义色未显示选中");
            var saved = editor.SaveDraft(); editor.Close();
            var reopened = new LibraryStore(store.Root).Data.Entries.Single(e => e.Id == saved.Id);
            Require(reopened.TitleColor == "#EC1DAB" && (newItem || (reopened.Tags == "旧标记" && reopened.Favorite)),
                "颜色或历史元数据未保留");
        }
    });

    internal static void PasteDropAndRemove(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root,"revision-input"));
        var path = Path.Combine(root,"模拟附件.txt"); File.WriteAllText(path, "仅用于验收");
        foreach (bool newItem in new[] {true,false})
        {
            var cat = store.Data.Categories[0].Id;
            var old = new Entry { CategoryId = cat, Title = "旧话术", Parts = new() { new() { Text = "旧正文" } } };
            var editor = new EntryEditor(store,newItem ? null : old,cat);
            var frame = Arrange(editor);
            var title = Controls(frame).OfType<TextBox>().Single(t => t.Tag == null);
            title.Text = "图文附件验证";
            var body = Controls(frame).OfType<TextBox>().Single(t => t.Tag is ContentPart);
            body.Text = "甲乙"; body.Select(1,0);
            var text = new DataObject(); text.SetText("文字");
            Require(!editor.TryPasteAttachment(body, text), "纯文本不应被图片分支接管");
            var img = new DataObject();
            img.SetImage(BitmapSource.Create(1,1,96,96,PixelFormats.Bgr32,null,new byte[] { 50,80,180,0 },4));
            Require(!editor.TryPasteAttachment(title, img) && editor.TryPasteAttachment(body, img), "图片粘贴目标错误");
            var dropped = new DataObject(DataFormats.FileDrop,new[] { path });
            editor.DropAttachments(dropped);
            frame = Arrange(editor);
            var sections = Controls(frame).OfType<EditorSections>().Single().Children.OfType<Border>().ToArray();
            Require(sections.Select(b => (string)b.Tag).SequenceEqual(new[] { "text","image","file","text" }) &&
                    sections[0].ActualHeight < sections[^1].ActualHeight, "图文分段顺序或末段填充不正确");
            var remove = Controls(sections[2]).OfType<Button>().Single(b => Equals(b.ToolTip, "移除这一段"));
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(File.Exists(path), "删除草稿分段不能删除附件源文件");
            editor.DropAttachments(dropped);
            var saved = editor.SaveDraft(); editor.Close();
            var entry = new LibraryStore(store.Root).Data.Entries.Single(x => x.Id == saved.Id);
            Require(entry.Parts.Select(p => p.Kind).SequenceEqual(new[] { "text","image","text","file" }) &&
                    entry.Parts[0].Text == "甲" && entry.Parts[2].Text == "乙" &&
                    File.Exists(store.AssetPath(entry.Parts[1])) && File.ReadAllText(store.AssetPath(entry.Parts[3])) == "仅用于验收",
                    "移除分段、再拖入文件后，持久化正文、图片或附件丢失");
        }
    });

    internal static void DialogThemes(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root,"revision-theme"));
        foreach (string theme in new[] { Preferences.GreenTheme, Preferences.ClayGlassTheme })
        {
            store.Change(d => d.Settings.Theme = theme);
            foreach (var dialog in new AppDialog[] { new SettingsDialog(store), new CategoryDialog(store), new EntryEditor(store,null,store.Data.Categories[0].Id) })
            {
                Arrange(dialog);
                Require((dialog.Background is LinearGradientBrush) == (theme == Preferences.ClayGlassTheme), "未应用当前主题：" + dialog.Title);
                Require(Equals(dialog.Foreground, dialog.FindResource("WindowInk")), "文字未同步主题：" + dialog.Title);
                dialog.Close();
            }
            var csv = new CsvImportDialog("标题,正文\n示例,合成文字", store);
            var frame = Arrange(csv,930,720);
            Require(!Controls(frame).OfType<TextBlock>().Any(t => t.Text.Contains("ColumnChoice")), "导入下拉框未显示真实列名");
            csv.Close();
        }
    });
}
