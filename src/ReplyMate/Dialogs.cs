using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ReplyMate;
public static class Ui
{
    public static Button Button(string label, Action action, bool primary = false) { var b = new Button { Content = label }; if (primary) b.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton"); b.Click += (_, _) => action(); return b; }
    public static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(4,10,4,4), TextWrapping = TextWrapping.Wrap };
    public static void Error(Window owner, Exception ex) => ThemedPrompt.Notify(owner, ex.Message, "操作未完成");
}
public partial class AppDialog : Window
{
    public AppDialog(string? theme = null)
    {
        SetResourceReference(StyleProperty,typeof(Window));
        Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri("/ReplyMate;component/DialogPalette.xaml",UriKind.Relative)
        });
        // Secondary dialogs created without a store inherit the running main window's theme.
        theme ??= Application.Current?.MainWindow?.TryFindResource(ThemeResources.ThemeKey) as string
            ?? Preferences.DefaultTheme;
        ThemeResources.ApplyMain(this, theme);
        SetResourceReference(BackgroundProperty,"RootPaper");
        SetResourceReference(ForegroundProperty,"WindowInk");
    }
    protected Brush Tone(string key) => ThemeResources.BrushFor(this,key);
}
public sealed class TargetDialog : AppDialog
{
    readonly ListBox list = new() { MinHeight = 200 };
    readonly Preferences preferences;
    public TargetWindow? Selected => list.SelectedItem as TargetWindow;
    public TargetDialog(Preferences? options = null)
    {
        preferences=options ?? new Preferences();
        Title = "选择吸附窗口"; Width = 560; Height = 430; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel { Margin = new Thickness(18) }; Content = panel;
        var top = new StackPanel(); top.Children.Add(Ui.Label("这里只显示吸附设置中已勾选的软件。请先打开聊天窗口，再点刷新。")); DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; bottom.Children.Add(Ui.Button("刷新", Reload)); bottom.Children.Add(Ui.Button("取消", () => DialogResult = false)); bottom.Children.Add(Ui.Button("吸附到此窗口", () => { if (Selected != null) DialogResult = true; }, true)); DockPanel.SetDock(bottom,Dock.Bottom); panel.Children.Add(bottom); panel.Children.Add(list);
        Reload();
    }
    void Reload()
    {
        list.ItemsSource = DesktopLink.Windows().Where(chat=>DockOptions.Selected(preferences,chat) ||
            DesktopLink.LocalChat(chat)!=null).ToArray();
        if (list.Items.Count > 0) list.SelectedIndex = 0;
    }
}
public sealed class EntryEditor : AppDialog
{
    readonly LibraryStore store;
    readonly EditorAssets editorAssets;
    readonly bool isNew;
    readonly TextBox title = new();
    readonly ComboBox major = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly ComboBox minor = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly EditorSections parts = new();
    readonly ScrollViewer composeScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    readonly List<(Button Button, string Id)> colorButtons = new();
    readonly List<TextBox> bodyInputs = new();
    // Empty image-adjacent inputs belong to the view, not the stored speech.
    readonly List<(ContentPart Part, string? Hint)> editorParts = new();
    readonly List<Category> pendingCategories = new();
    readonly string? editorGroupId;
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,5), Visibility = Visibility.Collapsed };
    Entry draft;
    TextBox? lastBody;
    string? insertAfterId;
    string initial;
    bool committed;
    public string? SavedId { get; private set; }

    public EntryEditor(LibraryStore store, Entry? entry, string cat, string? insertAfterId = null) : base(store.Data.Settings.Theme)
    {
        this.store = store; isNew = entry == null; this.insertAfterId = insertAfterId;
        editorAssets = new EditorAssets(store);
        draft = entry != null ? LibraryStore.Clone(entry) : new Entry { CategoryId = cat, Parts = new() { new ContentPart() } };
        editorGroupId = store.Data.Categories.FirstOrDefault(c => c.Id == draft.CategoryId)?.GroupId;
        Width = isNew ? 602 : 600; Height = 620; MinWidth = isNew ? 480 : 560; MinHeight = isNew ? 510 : 450;
        Title = isNew ? "新增话术" : "修改话术内容";
        WindowStyle = WindowStyle.None; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = isNew; UseLayoutRounding = true; SnapsToDevicePixels = true;
        BuildEditor();
        RenderParts(); initial = Signature();
        Closing += (_, e) =>
        {
            if (!committed && Signature() != initial &&
                !ThemedPrompt.Confirm(this, "还有未保存的修改。放弃这些修改吗？", "未保存的内容", "放弃修改"))
                e.Cancel = true;
        };
        Closed += (_, _) => editorAssets.FinishDraft();

        // TextBox handles bubbling drops itself. Intercept files before its native text handler.
        AllowDrop = true;
        PreviewDragEnter += AcceptFiles;
        PreviewDragOver += AcceptFiles;
        PreviewDrop += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            AcceptFiles(this, e);
            if (e.Effects != DragDropEffects.Copy) return;
            var target = bodyInputs.FirstOrDefault(b => b.IsMouseOver);
            if (target != null)
            {
                int index = target.GetCharacterIndexFromPoint(e.GetPosition(target), true);
                target.CaretIndex = index < 0 ? target.Text.Length : index;
                lastBody = target;
            }
            DropAttachments(e.Data);
        };
        // A bitmap-only clipboard disables TextBox's built-in Paste command. Capture Ctrl+V
        // at the tunneling key event, but leave ordinary text and title pastes entirely native.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control ||
                Keyboard.FocusedElement is not TextBox { Tag: ContentPart } body || !bodyInputs.Contains(body)) return;
            e.Handled = PasteFromClipboard(body);
        };
    }

    static void AcceptFiles(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = e.AllowedEffects & DragDropEffects.Copy;
        e.Handled = true;
    }

    void ShowError(string reason)
    {
        status.Foreground = Tone("ErrorInk");
        status.Text = reason;
        status.Visibility = string.IsNullOrEmpty(reason) ? Visibility.Collapsed : Visibility.Visible;
    }

    Button EditorButton(string caption, Action click, bool primary = false, bool flat = false)
    {
        var b = Ui.Button(caption, click, primary);
        if (flat) { b.Background = Brushes.Transparent; b.BorderThickness = new Thickness(0); }
        b.Padding = new Thickness(flat ? 3 : 10, 3, flat ? 3 : 10, 3);
        b.Margin = new Thickness(2,1,2,1);
        b.MinHeight = 25;
        return b;
    }

    static TextBlock Caption(string text) => new() { Text = text, Margin = new Thickness(0,0,0,5) };
    static void LabelControl(FrameworkElement control, string label) =>
        System.Windows.Automation.AutomationProperties.SetName(control, label);

    void BuildEditor()
    {
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 32, ResizeBorderThickness = new Thickness(5),
            GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0)
        });
        var root = new DockPanel();
        Content = new Border { Background = Tone("RootPaper"), BorderBrush = Tone("PanelEdge"), BorderThickness = new Thickness(1), Child = root };
        var bar = new DockPanel { Background = Tone("PanelBar"), Height = 33 };
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        void Chrome(string glyph, string name, Action action)
        {
            var b = EditorButton(glyph, action, flat:true);
            b.Width = 30; b.Margin = new Thickness(0); b.Padding = new Thickness(0); b.FontSize = 17;
            b.Foreground = Tone("BarInk");
            LabelControl(b, name); b.ToolTip = name;
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b);
        }
        Chrome("×", "关闭", Close);
        if (!isNew)
        {
            Chrome("□", "最大化或还原", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            Chrome("−", "最小化", () => WindowState = WindowState.Minimized);
        }
        bar.Children.Add(new TextBlock { Text = Title, Foreground = Tone("BarInk"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12,0,0,0), FontWeight = FontWeights.SemiBold });

        var form = new DockPanel { Margin = new Thickness(16,14,16,15) }; root.Children.Add(form);
        var head = new StackPanel(); DockPanel.SetDock(head, Dock.Top); form.Children.Add(head);

        if (isNew) head.Children.Add(CategoryRow());
        head.Children.Add(TitleRow());
        head.Children.Add(ToolRow());

        var foot = new StackPanel { Margin = new Thickness(0,13,0,0) }; DockPanel.SetDock(foot, Dock.Bottom); form.Children.Add(foot);
        foot.Children.Add(status);
        var actions = new DockPanel(); foot.Children.Add(actions);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (isNew) buttons.Children.Add(EditorButton("保存并继续新增", () => Save(true)));
        var cancel = EditorButton("取消", Close); cancel.MinWidth = 60; cancel.Foreground = Tone("SelectedTabInk");
        var confirm = EditorButton("确定", () => Save(false), primary:true); confirm.MinWidth = 60;
        buttons.Children.Add(cancel); buttons.Children.Add(confirm);
        DockPanel.SetDock(buttons, Dock.Right); actions.Children.Add(buttons);
        if (!isNew)
        {
            var extras = new StackPanel { Orientation = Orientation.Horizontal };
            extras.Children.Add(EditorButton("⌨ 自定义快捷键", () =>
            {
                try { if (MainWindow.TryEditShortcut(this, store, draft, out var result)) draft.Shortcut = result; }
                catch (Exception ex) { Ui.Error(this, ex); }
            }, flat:true));
            extras.Children.Add(EditorButton("调整分类", EditCategory, flat:true));
            actions.Children.Add(extras);
        }
        else actions.Children.Add(new TextBlock { Text = "Ctrl+V 粘贴图片，支持拖入附件", Foreground = Tone("MutedInk"),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

        composeScroll.Content = parts;
        parts.SetBinding(MinHeightProperty, new System.Windows.Data.Binding("ViewportHeight") { Source = composeScroll });
        form.Children.Add(composeScroll);
    }

    static void Field(Grid grid, int col, string label, UIElement control)
    {
        var stack = new StackPanel();
        stack.Children.Add(Caption(label)); stack.Children.Add(control);
        Grid.SetColumn(stack,col); grid.Children.Add(stack);
    }

    Grid CategoryRow()
    {
        var fields = new Grid { Margin = new Thickness(0,0,0,12) };
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var choice in new[] { major, minor })
        {
            choice.Margin = new Thickness(0); choice.MinHeight = 31; choice.Padding = new Thickness(6,4,6,4);
        }
        LabelControl(major, "一级分类"); LabelControl(minor, "二级分类");
        major.SelectionChanged += (_,_) => LoadSubcategories(null);
        ReloadCategories();
        Field(fields, 0, "一级分类", major);
        var sub = new DockPanel();
        var create = EditorButton("＋ 新建分类", AddCategory); create.Margin = new Thickness(5,0,0,0);
        DockPanel.SetDock(create,Dock.Right); sub.Children.Add(create); sub.Children.Add(minor);
        Field(fields, 2, "二级分类", sub);
        return fields;
    }

    Grid TitleRow()
    {
        var fields = new Grid { Margin = new Thickness(0,0,0,12) };
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Text = draft.Title; title.Height = 32; title.Margin = new Thickness(0); title.Padding = new Thickness(7,5,29,3);
        LabelControl(title, "话术标题");
        System.Windows.Automation.AutomationProperties.SetIsRequiredForForm(title, true);
        title.TextChanged += (_,_) => { if (!string.IsNullOrWhiteSpace(title.Text) && status.Text == "请填写话术标题。") ShowError(""); };
        var box = new Grid(); box.Children.Add(title);
        var clear = EditorButton("⊗", title.Clear, flat:true);
        clear.HorizontalAlignment = HorizontalAlignment.Right; clear.Foreground = Tone("MutedInk");
        clear.Width = 28; clear.Margin = new Thickness(0,0,2,0); clear.Padding = new Thickness(0); clear.FontSize = 16;
        LabelControl(clear, "清空标题"); box.Children.Add(clear);
        Field(fields, 0, "话术标题 *", box);
        var palette = new StackPanel { Orientation = Orientation.Horizontal, Height = 32 };
        foreach (var (id, name, hex) in ReplyTitleColors.Options)
        {
            var chip = Chip(name, () => SetTitleColor(id));
            chip.Background = (Brush)new BrushConverter().ConvertFromInvariantString(hex)!;
            chip.Foreground = ReplyTitleColors.UseWhiteInk(hex) ? Brushes.White : Brushes.Black;
            colorButtons.Add((chip, id)); palette.Children.Add(chip);
        }
        var custom = Chip("自定义颜色", () =>
        {
            if (TitleColorDialog.Pick(this, draft.TitleColor) is string hex) SetTitleColor(hex);
        });
        custom.Margin = new Thickness(0);
        colorButtons.Add((custom, "custom")); palette.Children.Add(custom);
        Field(fields, 2, "标题颜色", palette);
        UpdateTitlePalette();
        return fields;

        Button Chip(string name, Action pick)
        {
            var b = EditorButton("", pick);
            b.Width = b.Height = b.MinHeight = 24;
            b.Padding = new Thickness(0); b.Margin = new Thickness(0,0,4,0);
            b.ToolTip = name; b.FontSize = 15; b.FontWeight = FontWeights.SemiBold;
            LabelControl(b, name); return b;
        }
    }

    internal void SetTitleColor(string id)
    {
        var selection = ReplyTitleColors.Normalize(id);
        draft.TitleColor = selection.Length == 0 ? null : selection;
        UpdateTitlePalette();
    }

    void UpdateTitlePalette()
    {
        var selected = ReplyTitleColors.Normalize(draft.TitleColor);
        bool custom = !ReplyTitleColors.Options.Any(option => option.Id == selected);
        foreach (var (button,id) in colorButtons)
        {
            bool chosen = selected == id || (id == "custom" && custom);
            if (id == "custom")
            {
                var hex = ReplyTitleColors.BackgroundHex(selected);
                button.Background = custom && hex != null ? (Brush)new BrushConverter().ConvertFromInvariantString(hex)! : Tone("SelectedTabPaper");
                button.Foreground = custom && hex != null ? (ReplyTitleColors.UseWhiteInk(hex) ? Brushes.White : Brushes.Black) : Tone("SelectedTabInk");
            }
            button.Content = chosen ? "✓" : id == "custom" ? "＋" : "";
            button.BorderBrush = Tone(chosen ? "WindowInk" : "PreviewEdge");
            button.BorderThickness = new Thickness(chosen ? 2 : 1);
        }
    }

    static ContextMenu EditorMenu() =>
        Application.Current?.MainWindow is MainWindow main ? main.ThemedMenu() : new ContextMenu();

    DockPanel ToolRow()
    {
        var row = new DockPanel { Margin = new Thickness(0,0,0,5) };
        var label = Caption("话术内容"); label.Margin = new Thickness(0); label.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(label,Dock.Left); row.Children.Add(label);
        var tools = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        Button Tool(string icon, string name, Action action)
        {
            var button = EditorButton(name, action, flat:true);
            if (!isNew)
            {
                var face = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                face.Children.Add(new TextBlock { Text = icon, FontSize = 16, FontFamily = new FontFamily("Segoe UI Emoji"), Margin = new Thickness(0,0,3,0) });
                face.Children.Add(new TextBlock { Text = name, TextDecorations = TextDecorations.Underline, VerticalAlignment = VerticalAlignment.Center });
                button.Content = face;
            }
            LabelControl(button, name); tools.Children.Add(button); return button;
        }
        void Choices(Button button, params string[] options)
        {
            var menu = EditorMenu(); menu.PlacementTarget = button; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            foreach (var option in options)
            {
                var item = new MenuItem { Header = option };
                item.Click += (_,_) => InsertInline(option); menu.Items.Add(item);
            }
            button.Click += (_,_) => menu.IsOpen = true;
        }
        Choices(Tool("🙂","表情",()=>{}),"🙂","😊","👍","🎉","🙏","✅");
        Tool("▦","日期",()=>InsertInline(DateTime.Today.ToString("yyyy/M/d", System.Globalization.CultureInfo.InvariantCulture)));
        Tool("🖼","图片",()=>AddFiles("image"));
        Choices(Tool("Ⓣ","颜文字",()=>{}),"(◕‿◕)","(＾▽＾)","( •̀ ω •́ )✧","(づ￣ ³￣)づ");
        Tool("📎","文件",()=>AddFiles("file"));
        Tool("▤","添加分段",()=>AddBodySection().Focus());
        row.Children.Add(tools);
        return row;
    }

    List<Category> Categories() => store.Data.Categories.Where(c=>c.GroupId==editorGroupId).Concat(pendingCategories).ToList();

    void ReloadCategories()
    {
        var all = Categories();
        major.ItemsSource = all.Where(c => c.ParentId == null).ToList();
        var c = all.FirstOrDefault(x => x.Id == draft.CategoryId);
        major.SelectedValue = c?.ParentId ?? c?.Id;
        if (major.SelectedIndex < 0 && major.Items.Count > 0) major.SelectedIndex = 0;
        LoadSubcategories(c?.ParentId == null ? null : c.Id);
    }

    void LoadSubcategories(string? selected)
    {
        var parent = major.SelectedValue as string;
        var children = Categories().Where(c => parent != null && c.ParentId == parent).ToList();
        children.Insert(0,new Category { Id = "", Name = "不选二级分类" });
        minor.ItemsSource = children;
        minor.SelectedValue = selected ?? "";
        minor.IsEnabled = children.Count > 1;
    }

    void AddCategory()
    {
        Sync();
        var dialog = new NewCategoryDialog(Categories()) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result == null) return;
        dialog.Result.GroupId = editorGroupId;
        pendingCategories.Add(dialog.Result); draft.CategoryId = dialog.Result.Id; ReloadCategories();
    }

    void EditCategory()
    {
        var window = new AppDialog(store.Data.Settings.Theme) { Owner = this, Title = "调整分类", Width = 360,
            Height = 180, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var panel = new StackPanel { Margin = new Thickness(14) };
        var all = Categories();
        var cat = new ComboBox { DisplayMemberPath = "Name", SelectedValuePath = "Id",
            ItemsSource = all.Select(c => new Category { Id = c.Id, Name = c.ParentId == null ? c.Name :
                all.First(p => p.Id == c.ParentId).Name + " / " + c.Name }).ToList(), SelectedValue = draft.CategoryId };
        panel.Children.Add(Ui.Label("分类")); panel.Children.Add(cat);
        var save = Ui.Button("确定", () =>
        {
            if (cat.SelectedValue is string value) { draft.CategoryId = value; window.DialogResult = true; }
        }, true);
        save.HorizontalAlignment = HorizontalAlignment.Right;
        panel.Children.Add(save);
        window.Content = panel; window.ShowDialog();
    }

    string Signature() { Sync(); return System.Text.Json.JsonSerializer.Serialize(new { draft, pendingCategories }); }

    void Sync(ContentPart? insertionAnchor = null)
    {
        draft.Title = title.Text;
        // Tags and favorite flags are legacy metadata, not editable controls. Preserve the clone's values.
        if (isNew) draft.CategoryId = (minor.SelectedValue is string sub && sub.Length > 0 ? sub : major.SelectedValue as string) ?? draft.CategoryId;
        foreach (var box in bodyInputs) if (box.Tag is ContentPart p) p.Text = box.Text;
        draft.Parts = editorParts.Where(x => x.Hint == null || x.Part == insertionAnchor || !string.IsNullOrWhiteSpace(x.Part.Text))
            .Select(x => x.Part).ToList();
    }

    bool PasteFromClipboard(TextBox body)
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data == null) return false;
            return TryPasteAttachment(body, data);
        }
        catch (Exception ex) { ShowError("无法读取剪贴板：" + ex.Message); return true; }
    }

    internal bool TryPasteAttachment(TextBox body, IDataObject data)
    {
        if (!bodyInputs.Contains(body)) return false;
        if (data.GetDataPresent(DataFormats.FileDrop))
        {
            lastBody = body; DropAttachments(data); return true;
        }
        System.Windows.Media.Imaging.BitmapSource? bitmap = null;
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is Stream stream)
        {
            if (stream.CanSeek) stream.Position = 0;
            bitmap = System.Windows.Media.Imaging.BitmapFrame.Create(stream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }
        else if (data.GetDataPresent(DataFormats.Bitmap)) bitmap = data.GetData(DataFormats.Bitmap) as System.Windows.Media.Imaging.BitmapSource;
        if (bitmap == null) return false;
        lastBody = body; ShowError("");
        InsertAttachments(new[] { editorAssets.AddImage(bitmap) });
        return true;
    }

    internal void DropAttachments(IDataObject data)
    {
        try
        {
            if (data.GetData(DataFormats.FileDrop) is string[] paths) ImportFiles(paths);
        }
        catch (Exception ex) { ShowError("无法添加附件：" + ex.Message); }
    }

    void ReplaceAsset(ContentPart part)
    {
        var dialog = new OpenFileDialog { Filter = FileFilter(part.Kind) };
        if (dialog.ShowDialog(this) != true) return;
        try { Sync(); editorAssets.Replace(draft,part,dialog.FileName); RenderParts(); ShowError(""); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    TextBox AddBodySection()
    {
        if (editorParts.LastOrDefault() is { Hint: not null, Part: var tail } &&
            bodyInputs.LastOrDefault() is TextBox trailing && trailing.Tag == tail && trailing.Text.Length == 0)
        {
            trailing.BringIntoView();
            return lastBody = trailing;
        }
        Sync(); draft.Parts.Add(new ContentPart()); RenderParts();
        composeScroll.ScrollToBottom();
        return lastBody = bodyInputs[^1];
    }

    internal void InsertInline(string value)
    {
        var firstText = editorParts.FirstOrDefault(x => x.Hint == null && x.Part.Kind == "text").Part;
        var box = lastBody ?? bodyInputs.FirstOrDefault(b => b.Tag == firstText) ?? bodyInputs.LastOrDefault() ?? AddBodySection();
        var start = box.SelectionStart;
        box.SelectedText = value;
        box.Select(start + value.Length,0);
        box.Focus();
    }

    void RenderParts()
    {
        parts.Children.Clear(); bodyInputs.Clear(); lastBody = null;
        editorParts.Clear();
        // Restore the same editable gaps a freshly pasted image has, including before
        // the first picture and between consecutive pictures. Existing text wins.
        static string? ImageHint(bool before, bool after) => (before, after) switch {
            (true, true) => "在两张图片之间输入文字（选填）",
            (true, false) => "在图片后输入文字（选填）",
            (false, true) => "在图片前输入文字（选填）",
            _ => null
        };
        for (int i = 0; i < draft.Parts.Count; i++)
        {
            var part = draft.Parts[i];
            bool previousImage = i > 0 && draft.Parts[i-1].Kind == "image";
            if (part.Kind == "image" && (i == 0 || previousImage))
                editorParts.Add((new ContentPart(), ImageHint(previousImage,true)));
            bool nextImage = i+1 < draft.Parts.Count && draft.Parts[i+1].Kind == "image";
            editorParts.Add((part, part is { Kind:"text", Text.Length:0 } ? ImageHint(previousImage,nextImage) : null));
        }
        if (draft.Parts.LastOrDefault()?.Kind == "image")
            editorParts.Add((new ContentPart(), ImageHint(true,false)));
        foreach (var (p, imageHint) in editorParts)
        {
            var border = new Border
            {
                Background = Tone("SelectedTabPaper"), BorderBrush = Tone("PreviewEdge"), BorderThickness = new Thickness(1),
                CornerRadius = (CornerRadius)FindResource("ClayRadius"), Margin = new Thickness(0,parts.Children.Count == 0 ? 0 : 8,0,0),
                Padding = new Thickness(7,8,7,8), MinHeight = imageHint == null ? 58 : 46, Tag = p.Kind
            };
            var row = new DockPanel(); border.Child = row; parts.Children.Add(border);
            FrameworkElement hint = p.Kind == "text"
                ? new System.Windows.Shapes.Path { Data=(Geometry)FindResource("ReplyPageIcon"), Stroke=Tone("MutedInk"), StrokeLineJoin=PenLineJoin.Round,
                    Width=21, Height=15, VerticalAlignment=VerticalAlignment.Top, Margin=new Thickness(0,4,0,0) }
                : new TextBlock { Text=p.Kind=="image" ? "\uEB9F" : "\uE723", FontFamily=new FontFamily("Segoe MDL2 Assets"),
                    Width=21, Foreground=Tone("MutedInk"), FontSize=13, Margin=new Thickness(0,5,0,0) };
            DockPanel.SetDock(hint,Dock.Left); row.Children.Add(hint);
            void Remove()
            {
                Sync(); editorAssets.Remove(draft,p);
                if (draft.Parts.Count == 0) draft.Parts.Add(new ContentPart());
                RenderParts();
            }
            var remove = EditorButton("", Remove, flat:true);
            remove.Margin = new Thickness(4,0,0,0); remove.Padding = new Thickness(2); remove.VerticalAlignment = VerticalAlignment.Center;
            remove.Content = new Border { Background = Tone("MutedInk"), CornerRadius = new CornerRadius(9), Width = 17, Height = 17,
                Opacity = .66, Child = new TextBlock { Text = "×", HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, FontSize = 13 } };
            remove.ToolTip = "移除这一段"; LabelControl(remove, "移除这一段");
            DockPanel.SetDock(remove,Dock.Right); row.Children.Add(remove);

            var menu = EditorMenu();
            MenuItem Item(string name, Action action)
            {
                var item = new MenuItem { Header = name };
                item.Click += (_,_) => action();
                menu.Items.Add(item);
                return item;
            }
            if (p.Kind == "text")
            {
                var box = new TextBox { Text = p.Text, Tag = p, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0,1,0,2),
                    Margin = new Thickness(0), FontSize = 14, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
                LabelControl(box, imageHint ?? "话术内容"); bodyInputs.Add(box);
                box.GotKeyboardFocus += (_,_) => lastBody = box;
                box.IsKeyboardFocusWithinChanged += (_,_) =>
                    border.BorderBrush = Tone(box.IsKeyboardFocusWithin ? "SelectedTabInk" : "PreviewEdge");
                border.MouseLeftButtonDown += (_,e) =>
                {
                    if (box.IsMouseOver || remove.IsMouseOver || !box.Focus()) return;
                    e.Handled = true;
                };
                var field = new Grid(); field.Children.Add(box);
                var prompt = new TextBlock { Text = imageHint ?? "请输入话术", Foreground = Tone("MutedInk"),
                    Margin = new Thickness(0,2,0,0), IsHitTestVisible = false };
                void UpdatePrompt()
                {
                    prompt.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (imageHint != null) remove.Visibility = box.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                }
                box.TextChanged += (_,_) => UpdatePrompt(); UpdatePrompt(); field.Children.Add(prompt);
                menu.Items.Add(new MenuItem { Header = "剪切", Command = ApplicationCommands.Cut, CommandTarget = box });
                menu.Items.Add(new MenuItem { Header = "复制", Command = ApplicationCommands.Copy, CommandTarget = box });
                Item("粘贴", () => { if (!PasteFromClipboard(box)) box.Paste(); });
                menu.Items.Add(new Separator()); box.ContextMenu = menu; row.Children.Add(field);
            }
            else if (p.Kind == "image")
            {
                try
                {
                    var image = new Image { Source = MainWindow.LoadBitmap(store.AssetPath(p),360), MaxWidth = 180, MaxHeight = 112,
                        Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = p.Name };
                    LabelControl(image,p.Name); row.Children.Add(image);
                }
                catch { row.Children.Add(new TextBlock { Text = "图片缺失：" + p.Name, TextWrapping = TextWrapping.Wrap }); }
                Item("替换图片", () => ReplaceAsset(p));
            }
            else
            {
                row.Children.Add(new TextBlock { Text = p.Name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                Item("替换文件", () => ReplaceAsset(p));
            }
            var up = Item("上移", () => Move(p,-1));
            var down = Item("下移", () => Move(p,1));
            var delete = Item("移除这一段", Remove);
            if (imageHint != null)
                foreach (var item in new[] { up, down, delete })
                    item.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source=remove });
            border.ContextMenu = menu;
        }
    }

    void Move(ContentPart p, int delta)
    {
        Sync(); var i = draft.Parts.IndexOf(p); var next = i + delta;
        if (i >= 0 && next >= 0 && next < draft.Parts.Count) { draft.Parts.RemoveAt(i); draft.Parts.Insert(next,p); RenderParts(); }
    }

    static string FileFilter(string kind) => kind == "image" ? "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" : "所有文件|*.*";
    void AddFiles(string kind)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = FileFilter(kind) };
        if (dialog.ShowDialog(this) == true) ImportFiles(dialog.FileNames,kind);
    }

    void InsertAttachments(IReadOnlyList<ContentPart> attachments)
    {
        if (attachments.Count == 0) return;
        // Retain an empty slot for this insertion only so pasting before the first
        // image doesn't silently append at the end.
        Sync(lastBody?.Tag as ContentPart);
        int index = draft.Parts.Count;
        if (lastBody?.Tag is ContentPart active && draft.Parts.Contains(active))
        {
            index = draft.Parts.IndexOf(active);
            int caret = Math.Clamp(lastBody.CaretIndex, 0, active.Text.Length);
            if (caret > 0)
            {
                var tail = active.Text[caret..];
                active.Text = active.Text[..caret];
                index++;
                if (tail.Length > 0) draft.Parts.Insert(index, new ContentPart { Text = tail });
            }
        }
        else if (draft.Parts.LastOrDefault() is { Kind: "text", Text.Length: 0 }) index--;
        if (index >= draft.Parts.Count || draft.Parts[index].Kind != "text") draft.Parts.Insert(index,new ContentPart());
        var continuation = draft.Parts[index];
        draft.Parts.InsertRange(index,attachments);
        RenderParts();
        lastBody = bodyInputs.Single(box => box.Tag == continuation);
        lastBody.Select(0,0); lastBody.Focus(); lastBody.BringIntoView();
    }

    void ImportFiles(IEnumerable<string> paths, string? forcedKind = null)
    {
        ShowError("");
        var imported = new List<ContentPart>();
        foreach (var path in paths)
        {
            try
            {
                var kind = forcedKind ?? (new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" }
                    .Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase) ? "image" : "file");
                imported.Add(editorAssets.Import(path,kind));
            }
            catch (Exception ex) { ShowError(ex.Message); }
        }
        InsertAttachments(imported);
    }

    internal Entry SaveDraft()
    {
        Sync();
        var saved = store.SaveEntry(draft, pendingCategories, insertAfterId);
        editorAssets.FinishDraft();
        pendingCategories.Clear();
        SavedId = saved.Id;
        initial = Signature();
        return saved;
    }

    void Save(bool more)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(title.Text)) { ShowError("请填写话术标题。"); title.Focus(); return; }
            var saved = SaveDraft();
            if (!more)
            {
                committed = true;
                DialogResult = true;
                return;
            }
            if (insertAfterId != null) insertAfterId = saved.Id;
            draft = new Entry { CategoryId = saved.CategoryId, Parts = new() { new ContentPart() } };
            title.Clear(); UpdateTitlePalette(); ShowError("");
            RenderParts(); initial = Signature(); title.Focus();
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }
}

// Each segment grows to fit its text or attachment. Only the final text field occupies spare
// height. The outer ScrollViewer, not the individual text controls, handles overflow.
internal sealed class EditorSections : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double width = 0, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(available.Width,double.PositiveInfinity));
            width = Math.Max(width,child.DesiredSize.Width);
            height += child.DesiredSize.Height;
        }
        return new Size(width,height);
    }
    protected override Size ArrangeOverride(Size size)
    {
        double y = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var height = child.DesiredSize.Height;
            if (i == InternalChildren.Count - 1 && child is Border { Tag: "text" }) height = Math.Max(height,size.Height-y);
            child.Arrange(new Rect(0,y,size.Width,height));
            y += height;
        }
        return size;
    }
}
public sealed class CategoryDialog : AppDialog
{
    readonly LibraryStore store;
    readonly ListBox list = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly TextBox name = new();
    readonly ComboBox parent = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly Button saveChanges, deleteCategory;
    readonly string? groupId;
    public CategoryDialog(LibraryStore store, string? groupId = null) : base(store.Data.Settings.Theme)
    {
        this.groupId = groupId;
        this.store = store; Title = "管理分类"; Width = 470; Height = 530; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(18) }; Content = root;
        var bottom = new StackPanel(); DockPanel.SetDock(bottom,Dock.Bottom); root.Children.Add(bottom); bottom.Children.Add(Ui.Label("名称")); bottom.Children.Add(name); bottom.Children.Add(Ui.Label("上级分类（最多两级）")); bottom.Children.Add(parent);
        var buttons = new WrapPanel(); bottom.Children.Add(buttons);
        buttons.Children.Add(Ui.Button("新建", () => Act(() => { var value = CleanName(); var c = new Category { Name = value, GroupId = groupId, ParentId = parent.SelectedValue as string == "none" ? null : parent.SelectedValue as string }; store.Change(d => d.Categories.Add(c)); Reload(c.Id); })));
        saveChanges = Ui.Button("保存修改", () => Act(() => { var id = list.SelectedValue as string; if (id == null) return; var value = CleanName(); store.Change(d => { var c = d.Categories.First(x => x.Id == id); c.Name = value; c.ParentId = parent.SelectedValue as string == "none" ? null : parent.SelectedValue as string; }); Reload(id); }));
        buttons.Children.Add(saveChanges);
        deleteCategory = Ui.Button("删除空分类", () => Act(() =>
        {
            var id = list.SelectedValue as string;
            if (id == null) return;
            var category = store.Data.Categories.FirstOrDefault(c => c.Id == id);
            if (category == null) return;
            if (!ThemedPrompt.Confirm(this, $"确定删除空分类“{store.CategoryName(id)}”吗？此操作不能撤销。", "删除分类", "确认删除")) return;
            store.DeleteEmptyCategory(id);
            Reload();
        }));
        buttons.Children.Add(deleteCategory);
        bottom.Children.Add(Ui.Button("完成", Close)); root.Children.Add(list);
        list.SelectionChanged += (_, _) => UpdateSelection(); Reload();
    }
    string CleanName() { var value = name.Text.Trim(); if (value.Length == 0) throw new InvalidOperationException("请填写分类名称。"); return value; }
    void Act(Action action) { try { action(); } catch (Exception ex) { Ui.Error(this, ex); } }
    void UpdateSelection()
    {
        var selected = store.Data.Categories.FirstOrDefault(c => c.Id == list.SelectedValue as string);
        saveChanges.IsEnabled = deleteCategory.IsEnabled = selected != null;
        name.Text = selected?.Name ?? "";
        parent.SelectedValue = selected?.ParentId ?? "none";
    }
    void Reload(string? selectedId = null)
    {
        var roots = new List<Category> { new() { Id = "none", Name = "无（一级分类）" } };
        var categories = store.Data.Categories.Where(c => c.GroupId == groupId).ToList();
        roots.AddRange(categories.Where(c => c.ParentId == null));
        parent.ItemsSource = roots;
        list.ItemsSource = categories.Select(c => new Category { Id = c.Id, Name = store.CategoryName(c.Id) }).ToList();
        list.SelectedValue = selectedId;
        UpdateSelection();
        if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
    }
}
public sealed class SettingsDialog : AppDialog
{
    public SettingsDialog(LibraryStore store, Action? importText = null, Action? exportText = null, Action? backup = null, Action? restore = null, string initialPage = "常用设置", Action? downloadTemplate = null) : base(store.Data.Settings.Theme)
    {
        Title = "设置"; Width = 588; Height = 594; MinWidth = 530; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowStyle = WindowStyle.None;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this,new System.Windows.Shell.WindowChrome { CaptionHeight=32, ResizeBorderThickness=new Thickness(4), GlassFrameThickness=new Thickness(0) });
        var root = new DockPanel();
        root.SetResourceReference(Panel.BackgroundProperty,"RootPaper");
        var frame = new Border { BorderThickness=new Thickness(1), Child=root };
        frame.SetResourceReference(Border.BorderBrushProperty,"PanelEdge");
        Content = frame;
        var title = new DockPanel { Height=32 };
        title.SetResourceReference(Panel.BackgroundProperty,"PanelBar");
        DockPanel.SetDock(title,Dock.Top); root.Children.Add(title);
        foreach (var (glyph,name,action) in new (string,string,Action)[] { ("×","关闭",Close), ("−","最小化",()=>WindowState=WindowState.Minimized) })
        {
            var button = new Button { Content=glyph, Background=Brushes.Transparent, BorderThickness=new Thickness(0), Padding=new Thickness(0), Margin=new Thickness(0), Width=25 };
            button.SetResourceReference(Control.ForegroundProperty,"BarInk");
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button,true);
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            button.Click += (_,_)=>action(); DockPanel.SetDock(button,Dock.Right); title.Children.Add(button);
        }
        var heading = new TextBlock { Text="设置", VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(11,0,0,0) };
        heading.SetResourceReference(TextBlock.ForegroundProperty,"BarInk"); title.Children.Add(heading);
        var rail = new StackPanel { Margin=new Thickness(5,4,5,4) };
        var left = new Border { Width=98, BorderThickness=new Thickness(0,0,1,0), Child=rail };
        left.SetResourceReference(Border.BorderBrushProperty,"PreviewEdge");
        DockPanel.SetDock(left,Dock.Left); root.Children.Add(left);
        var right = new DockPanel { Margin=new Thickness(16,10,16,10) }; root.Children.Add(right);
        var footer = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
        DockPanel.SetDock(footer,Dock.Bottom); right.Children.Add(footer);
        var body = new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto }; right.Children.Add(body);
        var buttons = new Dictionary<string,Button>();
        var pages = new Dictionary<string,StackPanel>();
        void ShowPage(string id)
        {
            body.Content=pages[id]; body.ScrollToTop();
            foreach (var pair in buttons)
            {
                bool active=pair.Key==id;
                pair.Value.SetResourceReference(Control.ForegroundProperty,active ? "SelectedTabInk" : "WindowInk");
                if(active) pair.Value.SetResourceReference(Control.BackgroundProperty,"CategoryHover");
                else pair.Value.Background=Brushes.Transparent;
                pair.Value.FontWeight=active ? FontWeights.SemiBold : FontWeights.Normal;
                System.Windows.Automation.AutomationProperties.SetItemStatus(pair.Value,active ? "当前页" : "");
            }
        }
        StackPanel Page(string name)
        {
            var p = new StackPanel(); pages.Add(name,p);
            p.Children.Add(new TextBlock { Text=name, FontWeight=FontWeights.SemiBold, Margin=new Thickness(0,0,0,4) });
            var b = new Button { Content=name, Background=Brushes.Transparent, Foreground=Tone("WindowInk"), BorderThickness=new Thickness(0),
                Padding=new Thickness(2,6,2,6), Margin=new Thickness(0,1,0,1) };
            b.Click += (_,_)=>ShowPage(name); rail.Children.Add(b); buttons.Add(name,b); return p;
        }
        void Field(StackPanel p,string label,FrameworkElement field)
        {
            p.Children.Add(Ui.Label(label)); field.Width=255; field.HorizontalAlignment=HorizontalAlignment.Left;
            System.Windows.Automation.AutomationProperties.SetName(field,label); p.Children.Add(field);
        }
        Action? afterClose = null;
        Closed += (_,_) => { if(afterClose is Action action) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,action); };
        void ActionButton(StackPanel p,string name,Action? action)
        {
            if (action==null) return;
            var b=Ui.Button(name,()=>{afterClose=action; Close();},true);
            b.HorizontalAlignment=HorizontalAlignment.Left; p.Children.Add(b);
        }

        var s=store.Data.Settings;
        string[] clickValues={"preview","copy","fill"};
        var common=Page("常用设置");
        var click=new ComboBox { ItemsSource=new[]{"仅预览","复制文字","填入聊天框（不发送）"}, SelectedIndex=Array.IndexOf(clickValues,s.DoubleClickAction) };
        Field(common,"双击话术时",click);
        var send=new CheckBox { Content="开启直接发送（仅限已验收的本地测试会话）", IsChecked=s.DirectSend, Margin=new Thickness(4,14,4,4) };
        common.Children.Add(send);
        common.Children.Add(Ui.Label("微信：选择“填入聊天框（不发送）”并开启微信吸附。先点微信输入框，双击话术只填入草稿，不发送。左箭头只用于受支持的直接发送，不会改为填入。"));
        var ui=Page("界面设置");
        var theme=new ComboBox { ItemsSource=Preferences.Themes, SelectedValuePath=nameof(ThemeOption.Id),
            ItemTemplate=(DataTemplate)FindResource("ThemePickerItem"), SelectedValue=Preferences.NormalizeTheme(s.Theme) };
        TextSearch.SetTextPath(theme,nameof(ThemeOption.Name));
        string originalTheme = Preferences.NormalizeTheme(s.Theme);
        string CurrentTheme() => Preferences.NormalizeTheme(theme.SelectedValue as string);
        void ApplyPreview(string id)
        {
            if (Owner is MainWindow owner) ThemeResources.ApplyMain(owner,id);
            ThemeResources.ApplyMain(this,id);
        }
        theme.SelectionChanged += (_,_) => ApplyPreview(CurrentTheme());
        var font=new ComboBox { ItemsSource=new double[]{12,13,14,15,16,18,20}, SelectedItem=s.SidebarFontSize };
        Field(ui,"界面主题",theme); Field(ui,"正文与输入字号",font);
        var showSearch = new CheckBox { Content="显示底部搜索框", IsChecked=s.ShowSearchBox, Margin=new Thickness(4,12,4,4) };
        ui.Children.Add(showSearch);
        var railHeight = new Slider { Minimum=90, Maximum=700, TickFrequency=10, IsSnapToTickEnabled=false, Value=s.CategoryRailHeight, AutoToolTipPlacement=System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft };
        Field(ui,"分类区高度（像素）",railHeight);
        var attach=Page("吸附设置");
        var side=new ComboBox { ItemsSource=new[]{"右侧","左侧"}, SelectedIndex=s.Side=="right" ? 0 : 1 };
        Field(attach,"优先吸附位置（空间不够时自动换边）",side);
        var follow=new CheckBox { Content="自动跟随聊天软件", IsChecked=s.AutoAttach, Margin=new Thickness(4,12,4,4) };
        attach.Children.Add(follow);
        var wechat=DockOptions.Option("微信",s.AttachWeChat);
        var wecom=DockOptions.Option("企业微信",s.AttachWeCom);
        var ding=DockOptions.Option("钉钉",s.AttachDingTalk);
        attach.Children.Add(wechat); attach.Children.Add(wecom); attach.Children.Add(ding);
        attach.Children.Add(Ui.Label("开启吸附后，切到勾选的软件时自动跟随。关闭吸附会保留软件选择。"));
        if (importText!=null || restore!=null)
        {
            var p=Page("导入数据");
            p.Children.Add(Ui.Label("1 下载话术模板  2 填写标题、正文和一级分类  3 上传表格并确认预览。二级分类可留空。"));
            if (downloadTemplate != null)
            {
                var download = Ui.Button("下载话术模板",downloadTemplate);
                download.HorizontalAlignment=HorizontalAlignment.Left; p.Children.Add(download);
            }
            ActionButton(p,"上传模板并导入",importText);
            p.Children.Add(Ui.Label("表格仅导入文字。迁移图片和文件请使用完整备份。"));
            ActionButton(p,"从完整备份恢复",restore);
        }
        if (exportText!=null || backup!=null)
        {
            var p=Page("导出数据"); p.Children.Add(Ui.Label("CSV 仅含文字，完整备份会包含图片和文件。"));
            ActionButton(p,"导出文字表格（CSV）",exportText); ActionButton(p,"创建完整备份（含附件）",backup);
        }
        var keys=Page("快捷键");
        var toggle=new TextBox { Text=s.ToggleHotkey }; var search=new TextBox { Text=s.SearchHotkey };
        Field(keys,"显示 / 隐藏助手",toggle); Field(keys,"呼出搜索",search);
        keys.Children.Add(Ui.Label("格式示例：Ctrl+Alt+K。占用时会在主窗口提示。"));
        var cache=Page("缓存管理");
        var cachePath=Path.Combine(store.Root,"transfer-cache");
        cache.Children.Add(Ui.Label("这里存放发送前生成的附件副本，不是话术原件。不会自动清理。"));
        var cacheButton=Ui.Button("打开附件缓存目录",()=>{
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cachePath){UseShellExecute=true}); }
            catch(Exception ex){Ui.Error(this,ex);}
        });
        cacheButton.HorizontalAlignment=HorizontalAlignment.Left;
        cacheButton.IsEnabled=Directory.Exists(cachePath);
        if(!cacheButton.IsEnabled) cache.Children.Add(Ui.Label("当前没有附件缓存。"));
        cache.Children.Add(cacheButton);
        var about=Page("关于");
        about.Children.Add(Ui.Label("回复小精灵"));
        about.Children.Add(Ui.Label(MainWindow.TrayVersionLabel));
        var open=Ui.Button("打开资料保存位置",()=>{
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(store.Root){UseShellExecute=true}); }
            catch(Exception ex){Ui.Error(this,ex);}
        });
        open.HorizontalAlignment=HorizontalAlignment.Left; about.Children.Add(open);

        bool allowClose = false;
        bool prompting = false;
        bool SaveSettings()
        {
            try
            {
                if(!DesktopLink.ParseHotkey(toggle.Text,out var tm,out var tk) || !DesktopLink.ParseHotkey(search.Text,out var sm,out var sk))
                { ShowPage("快捷键"); throw new InvalidOperationException("快捷键格式不正确。"); }
                if(tm==sm && tk==sk) { ShowPage("快捷键"); throw new InvalidOperationException("两个快捷键不能相同。"); }
                store.Change(d=>{
                    d.Settings.Side=side.SelectedIndex==0 ? "right" : "left";
                    DockOptions.Save(d.Settings,follow,wechat,wecom,ding);
                    d.Settings.ShowSearchBox=showSearch.IsChecked==true;
                    d.Settings.CategoryRailHeight=railHeight.Value;
                    if (font.SelectedItem is double v && v != s.SidebarFontSize)
                    {
                        d.Settings.FontSize = v;
                        d.Settings.ExplicitFontSize = true;
                    }
                    if (theme.SelectedItem is ThemeOption option) d.Settings.Theme=option.Id;
                    d.Settings.DirectSend=send.IsChecked==true;
                    d.Settings.SendToWeChatSelf=false; // The live arrow is exclusively a draft action.
                    d.Settings.DoubleClickAction=click.SelectedIndex>=0 ? clickValues[click.SelectedIndex] : "preview";
                    d.Settings.ToggleHotkey=toggle.Text; d.Settings.SearchHotkey=search.Text;
                });
                return true;
            }
            catch(Exception ex){ Ui.Error(this,ex); return false; }
        }
        void SaveAndClose()
        {
            if(!SaveSettings()) return;
            allowClose=true;
            DialogResult=true;
        }
        Closing += (_,e) =>
        {
            if (allowClose || CurrentTheme()==originalTheme) return;
            e.Cancel=true;
            if (prompting) return;
            prompting=true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (ThemedPrompt.Confirm(this,"主题尚未保存。取消将恢复原主题，保存将保留新主题。","是否保存主题？","保存"))
                    {
                        SaveAndClose();
                        if(!allowClose) afterClose=null;
                    }
                    else
                    {
                        ApplyPreview(originalTheme);
                        allowClose=true;
                        Close();
                    }
                }
                finally { prompting=false; }
            }));
        };
        footer.Children.Add(Ui.Button("取消",Close));
        footer.Children.Add(Ui.Button("保存设置",SaveAndClose,true));
        ShowPage(buttons.ContainsKey(initialPage)?initialPage:"常用设置");
    }
}
