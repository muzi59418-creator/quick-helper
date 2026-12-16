using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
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
            editor.InsertInline("彩虹测试");
            editor.SetTitleColor("#ec1Dab");
            Require(Equals(color.Content, "✓"), "自定义色未显示选中");
            var saved = editor.SaveDraft(); editor.Close();
            var reopened = new LibraryStore(store.Root).Data.Entries.Single(e => e.Id == saved.Id);
            Require(reopened.TitleColor == "#EC1DAB" && (newItem || (reopened.Tags == "旧标记" && reopened.Favorite)),
                "颜色或历史元数据未保留");
        }
    });

    static RichTextBox Body(EntryEditor editor) => Controls(Arrange(editor)).OfType<RichTextBox>().Single();
    static DataObject Pixel()
    {
        var data = new DataObject();
        data.SetImage(BitmapSource.Create(1,1,96,96,PixelFormats.Bgr32,null,new byte[]{50,80,180,0},4));
        return data;
    }

    internal static void PasteDropAndRemove(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root,"revision-input"));
        var file = Path.Combine(root,"模拟附件.txt"); File.WriteAllText(file,"仅用于验收");
        var cat = store.Data.Categories[0].Id;
        var editor = new EntryEditor(store,new Entry { Title="图文附件", CategoryId=cat, Parts=new(){new(){Text="甲乙"}} },cat);
        var body = Body(editor);
        var run = (Run)((Paragraph)body.Document.Blocks.FirstBlock).Inlines.FirstInline;
        var caret = run.ContentStart.GetPositionAtOffset(1)!;
        body.Selection.Select(caret,caret);
        Require(!editor.TryPasteAttachment(body,new DataObject(DataFormats.UnicodeText,"文字")),"纯文字不应当成附件");
        Require(editor.TryPasteAttachment(body,Pixel()),"内联图片未接受");
        var drop = new DataObject(DataFormats.FileDrop,new[]{file});
        editor.DropAttachments(drop);
        var row = Controls(Arrange(editor)).OfType<Border>().Single(b=>Equals(b.Tag,"file"));
        Controls(row).OfType<Button>().Single(b=>Equals(b.ToolTip,"移除附件")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(File.Exists(file) && !Controls(Arrange(editor)).OfType<Border>().Any(b=>Equals(b.Tag,"file")),"附件不应删除原文件或残留行");
        editor.DropAttachments(drop);
        var saved = editor.SaveDraft(); editor.Close();
        var actual = new LibraryStore(store.Root).Data.Entries.Single(e=>e.Id==saved.Id).Parts;
        Require(actual.Select(p=>p.Kind).SequenceEqual(new[]{"text","image","text","file"}) &&
            actual[0].Text=="甲" && actual[2].Text=="乙" &&
            File.Exists(store.AssetPath(actual[1])) && File.ReadAllText(store.AssetPath(actual[3]))=="仅用于验收","图文与文件顺序错误");
    });

    internal static void ImageOnly(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root,"image-only"));
        var cat = store.Data.Categories[0].Id;
        var editor = new EntryEditor(store,new Entry { Title="纯图", CategoryId=cat },cat);
        Require(editor.TryPasteAttachment(Body(editor),Pixel()),"不能插入纯图");
        var saved = editor.SaveDraft(); editor.Close();
        var image = saved.Parts.Single();
        var bytes = File.ReadAllBytes(store.AssetPath(image));
        editor = new EntryEditor(store,saved,cat);
        var body = Body(editor);
        var inline = (InlineUIContainer)((Paragraph)body.Document.Blocks.FirstBlock).Inlines.FirstInline;
        body.CaretPosition = inline.ElementStart.GetInsertionPosition(LogicalDirection.Backward);
        editor.InsertInline("图前");
        body.CaretPosition = inline.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
        editor.InsertInline("图后");
        saved = editor.SaveDraft(); editor.Close();
        Require(saved.Parts.Select(p=>p.Kind).SequenceEqual(new[]{"text","image","text"}) &&
            saved.Parts[0].Text=="图前" && saved.Parts[2].Text=="图后" && saved.Parts[1].Asset==image.Asset,"纯图不能原位增补图文");
        var backup = Path.Combine(root,"rich-editor.zip"); store.Backup(backup);
        var restored = new LibraryStore(Path.Combine(root,"rich-restored")); restored.Restore(backup);
        var actual = restored.Data.Entries.Single(e=>e.Id==saved.Id);
        Require(actual.Parts[1].Kind=="image" && File.ReadAllBytes(restored.AssetPath(actual.Parts[1])).SequenceEqual(bytes),"备份破坏原图");
        LayoutChecks.CheckDialog(new EntryEditor(restored,actual,cat),560,450,Path.Combine(root,"rich-editor-min.png"),"图片","文件","取消","确定");
    });

    internal static void InsertBeforePicture(string root) => WithWindows(() =>
    {
        var store = new LibraryStore(Path.Combine(root,"rich-legacy"));
        var cat = store.Data.Categories[0].Id;
        var assets = new EditorAssets(store);
        var a = assets.AddImage(ThemeResources.Scene(Preferences.ForestTheme).Header);
        var b = assets.AddImage(ThemeResources.Scene(Preferences.SakuraTheme).Header);
        var path = Path.Combine(root,"旧文件.txt"); File.WriteAllText(path,"原始附件");
        var f = assets.Import(path,"file");
        var saved = store.SaveEntry(new Entry { Title="旧混排", CategoryId=cat, Parts=new(){new(){Text="旧正文"},a,f,b,new(){Text="旧结尾"}} },Array.Empty<Category>(),null);
        assets.FinishDraft();
        var editor = new EntryEditor(store,saved,cat);
        var unchanged = editor.SaveDraft(); editor.Close();
        Require(unchanged.Parts.Select(x=>(x.Kind,x.Text,x.Asset)).SequenceEqual(saved.Parts.Select(x=>(x.Kind,x.Text,x.Asset))),"打开保存改变旧版图文或附件顺序");
        editor = new EntryEditor(store,unchanged,cat);
        var body = Body(editor);
        var image = (InlineUIContainer)((Paragraph)body.Document.Blocks.OfType<Paragraph>().Last(p=>p.Inlines.FirstInline is InlineUIContainer)).Inlines.FirstInline;
        body.CaretPosition = image.ElementStart.GetInsertionPosition(LogicalDirection.Backward);
        Require(editor.TryPasteAttachment(body,Pixel()),"不能在旧图之前插入图片");
        unchanged = editor.SaveDraft(); editor.Close();
        var imgs = unchanged.Parts.Where(p=>p.Kind=="image").ToArray();
        Require(imgs.Length==3 && imgs[0].Asset==a.Asset && imgs[2].Asset==b.Asset && unchanged.Parts.Any(p=>p.Asset==f.Asset),"图间插入或旧附件保留失败");
    });

    internal static void ImageParagraphs(string root) => WithWindows(() =>
    {
        var store=new LibraryStore(Path.Combine(root,"image-paragraphs"));
        var cat=store.Data.Categories[0].Id;
        var assets=new EditorAssets(store);
        var image=assets.AddImage((BitmapSource)Pixel().GetImage());
        var draft=store.SaveEntry(new Entry {Title="图文段落",CategoryId=cat,
            Parts=new(){ new(){Text="第一段"},image,new(){Text="最后一段"} } },Array.Empty<Category>(),null);
        assets.FinishDraft();
        string?[] TextPlan(Entry e)=>WechatMixedDraft.Prepare(e,store.AssetPath).Select(p=>p.Text).ToArray();
        Require(TextPlan(draft).SequenceEqual(new string?[]{"第一段\n",null,"\n最后一段"}),"旧图文未沿用编辑器的分段");
        var editor=new EntryEditor(store,draft,cat);
        var body=Body(editor);
        Require(body.Document.Blocks.Count==3,"旧图文打开后没有分段");
        var first=body.Document.Blocks.FirstBlock!.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
        body.Selection.Select(first,first);
        editor.InsertInline("修改");
        var saved=editor.SaveDraft(); editor.Close();
        Require(saved.Parts[1].ParagraphBreaksBefore==1 && saved.Parts[2].ParagraphBreaksBefore==1 &&
            TextPlan(saved).SequenceEqual(new string?[]{"修改第一段\n",null,"\n最后一段"}),"继续编辑后丢失原有的图文分段");
        editor=new EntryEditor(store,saved,cat);
        body=Body(editor);
        var parts=body.Document.Blocks.OfType<Paragraph>().ToArray();
        var inlines=parts.SelectMany(p=>p.Inlines).ToArray();
        foreach(var p in parts) p.Inlines.Clear();
        body.Document.Blocks.Clear();
        var inline=new Paragraph();
        inline.Inlines.AddRange(inlines);
        body.Document.Blocks.Add(inline);
        saved=editor.SaveDraft(); editor.Close();
        Require(saved.Parts[1].ParagraphBreaksBefore==0 && saved.Parts[2].ParagraphBreaksBefore==0 &&
            TextPlan(saved).SequenceEqual(new string?[]{"修改第一段",null,"最后一段"}),"有意内联的图文不可强行分段");
        editor=new EntryEditor(store,saved,cat);
        Require(Body(editor).Document.Blocks.Count==1 &&
            ((Paragraph)Body(editor).Document.Blocks.FirstBlock!).Inlines.Count==3,"重开时忽略了内联");
        editor.Close();
        var backup=Path.Combine(root,"image-paragraphs.zip"); store.Backup(backup);
        var restored=new LibraryStore(Path.Combine(root,"image-paragraph-restored")); restored.Restore(backup);
        var restoredImage=restored.Data.Entries.Single(e=>e.Id==saved.Id).Parts[1];
        Require(restoredImage.ParagraphBreaksBefore==0 &&
            File.ReadAllBytes(restored.AssetPath(restoredImage)).SequenceEqual(File.ReadAllBytes(store.AssetPath(saved.Parts[1]))),
            "备份未保留原图或内联设置");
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
