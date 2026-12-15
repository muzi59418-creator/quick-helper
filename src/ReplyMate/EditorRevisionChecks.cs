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

    internal static void ImageOnly(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root, "image-only"));
        var assets = new EditorAssets(store);
        var banner = ThemeResources.Scene(Preferences.ForestTheme).Header;
        var original = assets.AddImage(new CroppedBitmap(banner, new Int32Rect(0,0,
            Math.Min(banner.PixelWidth,banner.PixelHeight*16/9),banner.PixelHeight)));
        var entry = store.SaveEntry(new Entry {
            Title = "图片话术示例", CategoryId = store.Data.Categories[0].Id, Parts = new() { original }
        },Array.Empty<Category>(),null);
        assets.FinishDraft();
        var originalBytes = File.ReadAllBytes(store.AssetPath(original));
        Entry Read(LibraryStore library) => library.Data.Entries.Single(e => e.Id == entry.Id);
        EntryEditor Open(LibraryStore library) => new(library, Read(library), entry.CategoryId);
        TextBox[] Inputs(EntryEditor editor) => Controls(Arrange(editor)).OfType<TextBox>().Where(t=>t.Tag is ContentPart).ToArray();
        store = new LibraryStore(store.Root);
        LayoutChecks.CheckDialog(Open(store),560,450,Path.Combine(root,"image-edit-min.png"),"图片","添加分段","确定","取消");
        LayoutChecks.CheckDialog(Open(store),600,620,Path.Combine(root,"image-edit.png"),"图片","添加分段","确定","取消");

        var editor = Open(store);
        var small = Arrange(editor,560,450);
        var scroller = Controls(small).OfType<ScrollViewer>().Single(s=>s.Content is EditorSections);
        Require(scroller.ScrollableHeight < 1, "最小编辑窗口不应裁切图后输入区。");
        var boxes = Inputs(editor);
        var picture = Controls((FrameworkElement)editor.Content).OfType<Image>().Single(i=>i.Source!=null);
        Require(boxes.Length==2 && boxes.All(t=>t.Text.Length==0 && t.Focusable && t.IsHitTestVisible && t.ActualHeight>20) &&
            boxes[0].TranslatePoint(new Point(0,boxes[0].ActualHeight),picture).Y<=0 &&
            boxes[1].TranslatePoint(new Point(),picture).Y>=picture.ActualHeight,
            "重开纯图没有可输入的图前、图后编辑区。");
        Controls((FrameworkElement)editor.Content).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="添加分段")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(Inputs(editor).Length==2,"添加分段重复产生空行。");
        editor.SaveDraft(); editor.Close();
        store = new LibraryStore(store.Root);
        var only = Read(store).Parts;
        Require(only.Count==1 && only[0].Asset==original.Asset && File.ReadAllBytes(store.AssetPath(only[0])).SequenceEqual(originalBytes),
            "直接保存纯图产生了空文字或改变了图片。");

        editor = Open(store);
        boxes = Inputs(editor);
        boxes[0].Text = "活动预览";
        boxes[1].Text = "详情见下图";
        boxes[1].Select(boxes[1].Text.Length,0);
        var pasted = new DataObject();
        pasted.SetImage(ThemeResources.Scene(Preferences.SakuraTheme).Header);
        Require(editor.TryPasteAttachment(boxes[1],pasted),"图后编辑框不能粘贴第二张图片。");
        Inputs(editor)[^1].Text = "欢迎体验";
        editor.SaveDraft(); editor.Close();
        store = new LibraryStore(store.Root);
        var mixed = Read(store).Parts;
        Require(mixed.Select(p=>p.Kind).SequenceEqual(new[]{"text","image","text","image","text"}) &&
            mixed[0].Text=="活动预览" && mixed[1].Asset==original.Asset && mixed[2].Text=="详情见下图" &&
            mixed[3].Asset!=original.Asset && mixed[4].Text=="欢迎体验", "重开后图文顺序或图片标识错误。");
        var backup = Path.Combine(root,"image-edit.zip");
        store.Backup(backup);
        var restored = new LibraryStore(Path.Combine(root,"image-restored"));
        restored.Restore(backup);
        var result = Open(restored);
        Require(Inputs(result).Select(t=>t.Text).SequenceEqual(new[]{"活动预览","详情见下图","欢迎体验"}) &&
            Controls((FrameworkElement)result.Content).OfType<Image>().Count(i=>i.Source!=null)==2 &&
            Read(restored).Parts.Select(p=>p.Kind).SequenceEqual(mixed.Select(p=>p.Kind)) &&
            Read(restored).Parts.Zip(mixed).Where(pair=>pair.First.Kind=="image").All(pair=>
                File.ReadAllBytes(restored.AssetPath(pair.First)).SequenceEqual(File.ReadAllBytes(store.AssetPath(pair.Second)))),
            "跨目录备份还原丢失内容或未显示原图。");
        result.Close();
        LayoutChecks.CheckDialog(Open(restored),600,620,Path.Combine(root,"image-edit-mixed.png"),"图片","添加分段","确定","取消");
    });

    internal static void InsertBeforePicture(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root, "image-first"));
        var assets = new EditorAssets(store);
        var image = assets.AddImage(ThemeResources.Scene(Preferences.ForestTheme).Header);
        var saved = store.SaveEntry(new Entry { Title="图片顺序验证", CategoryId=store.Data.Categories[0].Id,
            Parts = new() { image } },Array.Empty<Category>(),null);
        assets.FinishDraft();
        var editor = new EntryEditor(store,saved,saved.CategoryId);
        TextBox[] Inputs() => Controls(Arrange(editor)).OfType<TextBox>().Where(t=>t.Tag is ContentPart).ToArray();
        var data = new DataObject();
        data.SetImage(ThemeResources.Scene(Preferences.SakuraTheme).Header);
        Require(editor.TryPasteAttachment(Inputs()[0],data),"空的图前框不能粘图。");
        var file = Path.Combine(root,"图片说明.txt");
        File.WriteAllText(file,"图间拖入文件");
        editor.DropAttachments(new DataObject(DataFormats.FileDrop,new[]{file}));
        editor.SaveDraft(); editor.Close();
        store = new LibraryStore(store.Root);
        var actual = store.Data.Entries.Single(x=>x.Id==saved.Id);
        Require(actual.Parts.Select(p=>p.Kind).SequenceEqual(new[]{"image","file","image"}) &&
            actual.Parts[0].Asset!=image.Asset && actual.Parts[2].Asset==image.Asset &&
            File.ReadAllText(store.AssetPath(actual.Parts[1]))=="图间拖入文件","图前粘贴或拖入时发生位置偏移。");
        editor = new EntryEditor(store,actual,saved.CategoryId);
        var filePart = Controls(Arrange(editor)).OfType<Border>().Single(b=>Equals(b.Tag,"file"));
        Controls(filePart).OfType<Button>().Single(b=>Equals(b.ToolTip,"移除这一段")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var fields = Inputs();
        Require(fields.Length==3,"连续图片之间没有恢复输入区。");
        fields[1].Text="图片之间";
        editor.SaveDraft(); editor.Close();
        var final = new LibraryStore(store.Root).Data.Entries.Single(x=>x.Id==saved.Id);
        Require(final.Parts.Select(p=>p.Kind).SequenceEqual(new[]{"image","text","image"}) &&
            final.Parts[1].Text=="图片之间" && final.Parts[2].Asset==image.Asset,"保存时丢失图间文字或保留空段。");
    });

    internal static void DialogThemes(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root,"revision-theme"));
        foreach (var option in Preferences.Themes)
        {
            store.Change(d => d.Settings.Theme = option.Id);
            foreach (var dialog in new AppDialog[] { new SettingsDialog(store,initialPage:"界面设置"), new CategoryDialog(store), new EntryEditor(store,null,store.Data.Categories[0].Id) })
            {
                var surface = Arrange(dialog);
                if (dialog is SettingsDialog)
                {
                    var theme = Controls(surface).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "界面主题");
                    Require(Equals(theme.SelectedValue,option.Id) && theme.Items.Cast<ThemeOption>().SequenceEqual(Preferences.Themes),
                        "设置页主题名称或选项错误：" + option.Name);
                }
                Require(Equals(dialog.FindResource(ThemeResources.ThemeKey),option.Id) &&
                    dialog.Background is LinearGradientBrush, "未应用当前主题：" + dialog.Title);
                Require(Equals(dialog.Foreground, dialog.FindResource("WindowInk")), "文字未同步主题：" + dialog.Title);
                dialog.Close();
            }
            var csv = new CsvImportDialog("标题,正文\n示例,合成文字", store);
            var frame = Arrange(csv,930,720);
            Require(Equals(csv.FindResource(ThemeResources.ThemeKey),option.Id), "导入预览未同步主题");
            Require(!Controls(frame).OfType<TextBlock>().Any(t => t.Text.Contains("ColumnChoice")), "导入下拉框未显示真实列名");
            csv.Close();
        }
    });
}
