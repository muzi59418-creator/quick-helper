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
    public static void Error(Window owner, Exception ex) => MessageBox.Show(owner, ex.Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Information);
}
public class AppDialog : Window
{
    public AppDialog() { SetResourceReference(StyleProperty,typeof(Window)); }
}
public sealed class TargetDialog : AppDialog
{
    readonly ListBox list = new() { MinHeight = 200 };
    readonly CheckBox all = new() { Content = "显示其他窗口（仅用于吸附，不保证快捷填入）", Margin = new Thickness(5,12,5,6) };
    public TargetWindow? Selected => list.SelectedItem as TargetWindow;
    public TargetDialog()
    {
        Title = "选择吸附窗口"; Width = 560; Height = 430; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel { Margin = new Thickness(18) }; Content = panel;
        var top = new StackPanel(); top.Children.Add(Ui.Label("先打开微信、企业微信或钉钉，选择要跟随的窗口。")); top.Children.Add(all); DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; bottom.Children.Add(Ui.Button("刷新", Reload)); bottom.Children.Add(Ui.Button("取消", () => DialogResult = false)); bottom.Children.Add(Ui.Button("吸附到此窗口", () => { if (Selected != null) DialogResult = true; }, true)); DockPanel.SetDock(bottom,Dock.Bottom); panel.Children.Add(bottom); panel.Children.Add(list);
        all.Checked += (_, _) => Reload(); all.Unchecked += (_, _) => Reload(); Reload();
    }
    void Reload() { list.ItemsSource = DesktopLink.Windows(all.IsChecked == true); if (list.Items.Count > 0) list.SelectedIndex = 0; }
}
public sealed class EntryEditor : AppDialog
{
    readonly LibraryStore store;
    readonly EditorAssets editorAssets;
    Entry draft;
    readonly bool isNew;
    string? insertAfterId;
    readonly TextBox title = new(), tags = new();
    readonly ComboBox category = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly StackPanel parts = new();
    readonly ComboBox major = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly ComboBox minor = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    ScrollViewer? composeScroll;
    TextBox? lastBody;
    readonly List<(Button Button, string Id)> colorButtons = new();
    readonly List<TextBox> bodyInputs = new();
    readonly CheckBox favorite = new() { Content = "收藏这条资料", Margin = new Thickness(5,8,5,8) };
    readonly TextBlock status = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
    string initial;
    bool committed;
    readonly List<Category> pendingCategories = new();
    public string? SavedId { get; private set; }
    public EntryEditor(LibraryStore store, Entry? entry, string cat, string? insertAfterId = null)
    {
        this.store = store; isNew = entry == null; this.insertAfterId = insertAfterId;
        editorAssets = new EditorAssets(store);
        draft = entry != null ? LibraryStore.Clone(entry) : new Entry { CategoryId = cat, Order = store.Data.Entries.Count, Parts = new() { new ContentPart() } };
        Title = isNew ? "新增话术" : "编辑话术"; Width = 650; Height = 710; MinWidth = 500; MinHeight = 640; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (isNew) BuildNewEditor();
        else BuildReferenceEditor();
        RenderParts(); initial = Signature();
        Closing += (_, e) => { if (!committed && Signature() != initial && MessageBox.Show(this, "还有未保存的修改。放弃这些修改吗？", "未保存的内容", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) e.Cancel = true; };
        Closed += (_, _) => editorAssets.FinishDraft();
        AllowDrop = true; DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }; Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) ImportFiles(paths); };
    }
    void BuildReferenceEditor()
    {
        Width = 600; Height = 620; MinWidth = 560; MinHeight = 450;
        Title = "修改话术内容"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false; Background = Paper; Foreground = Dark; FontSize = 13;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this,new System.Windows.Shell.WindowChrome {
            CaptionHeight = 32, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0)
        });
        var frame = new Border { BorderBrush = Green, BorderThickness = new Thickness(1), Background = Paper };
        var root = new DockPanel(); frame.Child = root; Content = frame;
        var bar = new DockPanel { Background = Green, Height = 32 };
        DockPanel.SetDock(bar,Dock.Top); root.Children.Add(bar);
        void Chrome(string glyph,string name,Action action)
        {
            var b = EditorButton(glyph,action,true,true);
            b.Width=24; b.Margin=new Thickness(0); b.Padding=new Thickness(0); b.FontSize=17;
            LabelControl(b,name); b.ToolTip=name;
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(b,true);
            DockPanel.SetDock(b,Dock.Right); bar.Children.Add(b);
        }
        Chrome("×","关闭",Close);
        Chrome("□","最大化或还原",() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        Chrome("−","最小化",() => WindowState = WindowState.Minimized);
        var brand = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(10,0,0,0), VerticalAlignment=VerticalAlignment.Center };
        brand.Children.Add(new Image { Source=new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/quick-helper.ico")),Width=15,Height=15,Margin=new Thickness(0,0,6,0) });
        brand.Children.Add(new TextBlock { Text=Title,Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center });
        bar.Children.Add(brand);

        var form = new DockPanel { Margin = new Thickness(16,14,16,15) }; root.Children.Add(form);
        var head = new StackPanel(); DockPanel.SetDock(head,Dock.Top); form.Children.Add(head);
        head.Children.Add(new TextBlock { Text="说明：当前为个人话术，仅保存在本机。", Foreground=EditorColor(147,147,147), FontSize=12,Margin=new Thickness(0,2,0,14) });
        var titleLabel = Caption("话术标题（可不填）"); titleLabel.Margin=new Thickness(0,0,0,4); head.Children.Add(titleLabel);
        ReloadCategories(); category.SelectedValue=draft.CategoryId; title.Text=draft.Title; tags.Text=draft.Tags; favorite.IsChecked=draft.Favorite;
        var titleRow=new Grid { Margin=new Thickness(0,0,0,16) };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition());
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        title.Height=32; title.Margin=new Thickness(0); title.Padding=new Thickness(7,5,28,3); title.BorderBrush=Pale;
        LabelControl(title,"话术标题");
        var titleBox=new Grid { Margin=new Thickness(0,0,14,0) }; titleBox.Children.Add(title);
        var clear=EditorButton("⊗",title.Clear,flat:true); clear.HorizontalAlignment=HorizontalAlignment.Right;
        clear.Foreground=EditorColor(168,175,179); clear.Width=29; clear.Margin=new Thickness(0,0,4,0); clear.Padding=new Thickness(0); clear.FontSize=17;
        LabelControl(clear,"清空标题"); titleBox.Children.Add(clear); titleRow.Children.Add(titleBox);
        var palette=new StackPanel { Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center };
        string[] swatches={"#FFFFFF","#FF8938","#168BF8","#EE67FA","#AB60F5","#42BF26","#F27D92","#00AFB4","#C99566","#5B6975"};
        for(int i=0;i<ReplyTitleColors.Options.Count;i++)
        {
            var (id,name,_) = ReplyTitleColors.Options[i];
            var chip=EditorButton("",() => { draft.TitleColor=id.Length==0 ? null : id; UpdateTitlePalette(); });
            chip.Width=24; chip.Height=24; chip.MinHeight=24; chip.Padding=new Thickness(0); chip.Margin=new Thickness(0,0,i==swatches.Length-1?0:4,0);
            chip.Background=(Brush)new BrushConverter().ConvertFromInvariantString(swatches[i])!; chip.Foreground=id.Length==0?Brushes.Black:Brushes.White;
            chip.FontWeight=FontWeights.Bold; chip.FontSize=16; LabelControl(chip,name); chip.ToolTip=name;
            colorButtons.Add((chip,id)); palette.Children.Add(chip);
        }
        Grid.SetColumn(palette,1); titleRow.Children.Add(palette); head.Children.Add(titleRow); UpdateTitlePalette();

        var toolRow = new DockPanel { Margin=new Thickness(0,0,0,4) };
        var label = Caption("话术内容"); label.Margin=new Thickness(0); label.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(label,Dock.Left); toolRow.Children.Add(label);
        var tools=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
        Button Tool(string icon,string name,Action action)
        {
            var b=EditorButton(name,action,flat:true); b.Margin=new Thickness(2,0,0,0); b.Padding=new Thickness(2,0,2,0); b.MinHeight=24;
            var face=new StackPanel { Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center };
            face.Children.Add(new TextBlock { Text=icon,FontSize=16, FontFamily=new FontFamily("Segoe UI Emoji"),Margin=new Thickness(0,0,3,0),VerticalAlignment=VerticalAlignment.Center });
            face.Children.Add(new TextBlock { Text=name,FontSize=13,TextDecorations=TextDecorations.Underline,VerticalAlignment=VerticalAlignment.Center });
            b.Content=face; LabelControl(b,name); tools.Children.Add(b); return b;
        }
        void Choices(Button b,params string[] values)
        {
            var menu=new ContextMenu { PlacementTarget=b, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach(var value in values) { var item=new MenuItem { Header=value }; item.Click+=(_,_) => InsertInline(value); menu.Items.Add(item); }
            b.Click+=(_,_)=>menu.IsOpen=true;
        }
        Choices(Tool("🙂","表情",()=>{}),"🙂","😊","👍","🎉","🙏","✅");
        Tool("▦","日期",()=>InsertInline(DateTime.Today.ToString("yyyy/M/d",System.Globalization.CultureInfo.InvariantCulture)));
        var pic=Tool("🖼","图片",()=>AddFiles("image"));
        var pictureMenu=new ContextMenu(); var paste=new MenuItem { Header="粘贴图片" }; paste.Click+=(_,_)=>PasteImage(); pictureMenu.Items.Add(paste); pic.ContextMenu=pictureMenu;
        Choices(Tool("Ⓣ","颜文字",()=>{}),"(◕‿◕)","(＾▽＾)","( •̀ ω •́ )✧","(づ￣ ³￣)づ");
        Tool("📎","文件",()=>AddFiles("file"));
        Tool("▤","添加分段",()=>AddBodySection().Focus());
        toolRow.Children.Add(tools); head.Children.Add(toolRow);

        var foot=new StackPanel { Margin=new Thickness(0,21,0,0) }; DockPanel.SetDock(foot,Dock.Bottom); form.Children.Add(foot);
        status.Margin=new Thickness(0,0,0,4); status.Visibility=Visibility.Visible; status.LayoutUpdated+=(_,_) => { var wanted=status.Text.Length==0?Visibility.Collapsed:Visibility.Visible; if(status.Visibility!=wanted)status.Visibility=wanted; };
        foot.Children.Add(status);
        var actions=new DockPanel(); foot.Children.Add(actions);
        var buttons=new StackPanel { Orientation=Orientation.Horizontal };
        var cancel=EditorButton("取消",Close); cancel.Width=64; cancel.Margin=new Thickness(0,0,16,0); cancel.Foreground=Green; cancel.BorderBrush=Green;
        var confirm=EditorButton("确定",()=>Save(false),true); confirm.Width=64; confirm.Margin=new Thickness(0);
        confirm.BorderBrush=Green; buttons.Children.Add(cancel); buttons.Children.Add(confirm);
        DockPanel.SetDock(buttons,Dock.Right); actions.Children.Add(buttons);
        var hot=EditorButton("⌨ 自定义快捷键",()=>{
            try{ if(MainWindow.TryEditShortcut(this,store,draft,out var result))draft.Shortcut=result; }
            catch(Exception ex){Ui.Error(this,ex);}
        },flat:true);
        hot.Margin=new Thickness(0); hot.Padding=new Thickness(0); hot.Foreground=EditorColor(231,100,26); hot.ToolTip="为这一条话术设置快捷键";
        DockPanel.SetDock(hot,Dock.Left); actions.Children.Add(hot);
        actions.Children.Add(new TextBlock { Text="图片和文件仅保存在本机，不会同步。",FontSize=12,Foreground=EditorColor(147,147,147),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis });
        composeScroll=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=Brushes.White,Content=parts };
        form.Children.Add(new Border { Background=Brushes.White,BorderBrush=Pale,BorderThickness=new Thickness(1),Child=composeScroll });

        var more=new ContextMenu();
        var details=new MenuItem { Header="分类和标签" };
        details.Click+=(_,_)=>EditMetadata();
        more.Items.Add(details); titleBox.ContextMenu=more; bar.ContextMenu=more;
    }

    void EditMetadata()
    {
        Sync();
        var w=new AppDialog { Owner=this,Title="话术属性",Width=360,Height=264,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize };
        var panel=new StackPanel { Margin=new Thickness(14) };
        var cat=new ComboBox { ItemsSource=category.ItemsSource,DisplayMemberPath="Name",SelectedValuePath="Id",SelectedValue=category.SelectedValue };
        var tagBox=new TextBox { Text=tags.Text }; var star=new CheckBox { Content="收藏",IsChecked=favorite.IsChecked,Margin=new Thickness(4,8,0,4) };
        panel.Children.Add(Ui.Label("分类")); panel.Children.Add(cat); panel.Children.Add(Ui.Label("标签")); panel.Children.Add(tagBox);
        panel.Children.Add(EditorButton("确定",()=>{ category.SelectedValue=cat.SelectedValue; tags.Text=tagBox.Text; favorite.IsChecked=star.IsChecked; w.DialogResult=true; },true));
        w.Content=panel; w.ShowDialog();
    }

    void RenderReferenceParts()
    {
        parts.Margin=new Thickness(7,9,8,8);
        foreach(var p in draft.Parts.ToList())
        {
            var row=new DockPanel { Margin=new Thickness(0,p.Kind=="text"?0:5,0,p.Kind=="text"?1:4), LastChildFill=true };
            var hint=new TextBlock { Text=p==draft.Parts.First()?"▣":"",Width=19,Foreground=EditorColor(114,106,54),FontSize=12,Margin=new Thickness(0,3,0,0) };
            DockPanel.SetDock(hint,Dock.Left); row.Children.Add(hint);
            var menu=new ContextMenu();
            void Item(string label,Action action) { var item=new MenuItem { Header=label }; item.Click+=(_,_)=>action(); menu.Items.Add(item); }
            if(p.Kind=="text")
            {
                var box=RegisterBody(new TextBox { Text=p.Text,Tag=p,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=24,
                    Background=Brushes.White,BorderThickness=new Thickness(0),Padding=new Thickness(0,1,0,2),Margin=new Thickness(0),FontSize=14,
                    VerticalScrollBarVisibility=ScrollBarVisibility.Disabled });
                CommandManager.AddPreviewExecutedHandler(box,(_,args)=> { if(args.Command==ApplicationCommands.Paste && Clipboard.ContainsImage()) { args.Handled=true; PasteImage(); } });
                foreach(var (label,command) in new[] { ("剪切",ApplicationCommands.Cut),("复制",ApplicationCommands.Copy),("粘贴",ApplicationCommands.Paste) })
                    menu.Items.Add(new MenuItem { Header=label,Command=command,CommandTarget=box });
                menu.Items.Add(new Separator()); box.ContextMenu=menu; row.Children.Add(box);
            }
            else if(p.Kind=="image")
            {
                try
                {
                    var image=new Image { Source=MainWindow.LoadBitmap(store.AssetPath(p),360),MaxWidth=128,MaxHeight=75,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left,ToolTip=p.Name };
                    LabelControl(image,p.Name); image.ContextMenu=menu; row.Children.Add(image);
                }
                catch { row.Children.Add(new TextBlock { Text="图片缺失："+p.Name }); }
                Item("替换图片",()=>ReplaceAsset(p));
            }
            else
            {
                var chip=new TextBlock { Text="📎 "+p.Name,Foreground=Dark,TextWrapping=TextWrapping.Wrap };
                chip.ContextMenu=menu; row.Children.Add(chip); Item("替换文件",()=>ReplaceAsset(p));
            }
            Item("上移",()=>Move(p,-1)); Item("下移",()=>Move(p,1));
            Item("移除这一段",()=>{ Sync(); editorAssets.Remove(draft,p); if(draft.Parts.Count==0)draft.Parts.Add(new ContentPart()); RenderParts(); });
            row.ContextMenu=menu; parts.Children.Add(row);
        }
    }

    static Brush EditorColor(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r,g,b));
    static readonly Brush Green = EditorColor(0,177,82), Paper = EditorColor(244,244,244),
        Pale = EditorColor(196,216,218), Muted = EditorColor(92,109,117), Dark = EditorColor(36,51,59);

    Button EditorButton(string caption, Action click, bool primary = false, bool flat = false)
    {
        var button = Ui.Button(caption,click);
        button.Style = FlatEditorButton;
        button.Background = primary ? Green : flat ? Brushes.Transparent : Brushes.White;
        button.Foreground = primary ? Brushes.White : Dark;
        button.BorderBrush = Pale;
        button.BorderThickness = flat ? new Thickness(0) : new Thickness(1);
        button.Padding = new Thickness(flat ? 6 : 11, 3, flat ? 6 : 11, 3);
        button.Margin = new Thickness(2,1,2,1);
        button.MinHeight = 25;
        return button;
    }

    static Style FlatEditorButton
    {
        get
        {
            var style = new Style(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border),"Frame");
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.OpacityProperty,0.80,"Frame")); template.Triggers.Add(hover);
            style.Setters.Add(new Setter(Control.TemplateProperty,template));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty,Cursors.Hand));
            return style;
        }
    }
    static TextBlock Caption(string text) => new() { Text = text, Foreground = Dark, Margin = new Thickness(0,0,0,5) };
    static void LabelControl(FrameworkElement control,string label) =>
        System.Windows.Automation.AutomationProperties.SetName(control,label);
    static Grid Prompted(TextBox box,string hint)
    {
        LabelControl(box,hint);
        var grid = new Grid();
        grid.Children.Add(box);
        var placeholder = new TextBlock { Text = hint, Foreground = Muted, Margin = new Thickness(9,8,5,0), IsHitTestVisible = false };
        grid.Children.Add(placeholder);
        void Update() => placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_,_) => Update(); Update();
        return grid;
    }
    void BuildNewEditor()
    {
        Width = 602; Height = 620; MinWidth = 480; MinHeight = 510;
        WindowStyle = WindowStyle.None; Background = Paper; Foreground = Dark;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this,new System.Windows.Shell.WindowChrome {
            CaptionHeight = 30, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0)
        });
        var frame = new Border { BorderBrush = Green, BorderThickness = new Thickness(1), Background = Paper };
        var root = new DockPanel(); frame.Child = root; Content = frame;
        var bar = new DockPanel { Background = Green, Height = 33 };
        DockPanel.SetDock(bar,Dock.Top); root.Children.Add(bar);
        var close = EditorButton("×",Close,primary:true,flat:true);
        close.Width = 34; close.Margin = new Thickness(0); close.FontSize = 19;
        LabelControl(close,"关闭"); System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(close,true);
        DockPanel.SetDock(close,Dock.Right); bar.Children.Add(close);
        bar.Children.Add(new TextBlock { Text = "新增话术", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12,0,0,0), FontWeight = FontWeights.SemiBold });

        var form = new DockPanel { Margin = new Thickness(15,15,15,13) }; root.Children.Add(form);
        var head = new StackPanel(); DockPanel.SetDock(head,Dock.Top); form.Children.Add(head);
        var scope = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,1,0,4) };
        scope.Children.Add(Caption("话术类型："));
        scope.Children.Add(new TextBlock { Text = "个人话术", Foreground = Dark, FontWeight = FontWeights.SemiBold });
        head.Children.Add(scope);
        head.Children.Add(new TextBlock { Text = "仅保存在本机 不同步", Foreground = Muted, Margin = new Thickness(0,0,0,15) });

        Grid Columns()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            return grid;
        }
        void Field(Grid grid,int col,string label,UIElement control)
        {
            var stack = new StackPanel(); stack.Children.Add(Caption(label)); stack.Children.Add(control);
            Grid.SetColumn(stack,col); grid.Children.Add(stack);
        }
        foreach (var choice in new[] { major,minor })
        {
            choice.Margin = new Thickness(0); choice.MinHeight = 30; choice.Padding = new Thickness(6,4,6,4);
        }
        LabelControl(major,"一级分类"); LabelControl(minor,"二级分类（可不选）");
        major.SelectionChanged += (_,_) => LoadSubcategories(null);
        ReloadCategories();
        var cat = Columns(); cat.Margin = new Thickness(0,0,0,12);
        Field(cat,0,"请选择一级分类",major);
        var sub = new DockPanel();
        var create = EditorButton("＋ 新建分类",AddCategory); create.Margin = new Thickness(5,0,0,0);
        DockPanel.SetDock(create,Dock.Right); sub.Children.Add(create); sub.Children.Add(minor);
        Field(cat,2,"请选择二级分类（可不选）",sub); head.Children.Add(cat);

        foreach (var box in new[] { title,tags })
        {
            box.Margin = new Thickness(0); box.Height = 31; box.Padding = new Thickness(7,5,7,3); box.BorderBrush = Pale;
        }
        title.Text = draft.Title; tags.Text = draft.Tags; favorite.IsChecked = draft.Favorite;
        var info = Columns(); info.Margin = new Thickness(0,0,0,12);
        Field(info,0,"话术标题（可不填）",Prompted(title,"留空时自动取正文开头"));
        Field(info,2,"标签（可不填）",Prompted(tags,"多个标签用空格分隔"));
        head.Children.Add(info); head.Children.Add(TitlePalette());

        var toolRow = new DockPanel();
        var label = Caption("话术内容"); label.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(label,Dock.Left); toolRow.Children.Add(label);
        var tools = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var emoji = EditorButton("表情",() => { },flat:true);
        var emojiMenu = new ContextMenu();
        foreach (var value in new[] { "🙂", "😊", "👍", "🎉", "🙏", "✅" })
        {
            var item = new MenuItem { Header = value };
            item.Click += (_,_) => InsertInline(value);
            emojiMenu.Items.Add(item);
        }
        emojiMenu.PlacementTarget = emoji;
        emojiMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        emoji.Click += (_,_) => emojiMenu.IsOpen = true;
        tools.Children.Add(emoji);
        tools.Children.Add(EditorButton("日期", () => InsertInline(DateTime.Today.ToString("yyyy/M/d", System.Globalization.CultureInfo.InvariantCulture)),flat:true));
        tools.Children.Add(EditorButton("图片",() => AddFiles("image"),flat:true));
        tools.Children.Add(EditorButton("文字",() => BodyForInsert().Focus(),flat:true));
        tools.Children.Add(EditorButton("粘贴图片",PasteImage,flat:true));
        tools.Children.Add(EditorButton("文件",() => AddFiles("file"),flat:true));
        tools.Children.Add(EditorButton("添加分段",() => AddBodySection().Focus(),flat:true));
        toolRow.Children.Add(tools); head.Children.Add(toolRow);

        var foot = new StackPanel { Margin = new Thickness(0,9,0,0) };
        DockPanel.SetDock(foot,Dock.Bottom); form.Children.Add(foot);
        status.Margin = new Thickness(0,0,0,4); foot.Children.Add(status);
        var actions = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(EditorButton("保存并继续新增",() => Save(true)));
        buttons.Children.Add(EditorButton("取消",Close));
        buttons.Children.Add(EditorButton("确定",() => Save(false),primary:true));
        DockPanel.SetDock(buttons,Dock.Right); actions.Children.Add(buttons);
        favorite.Content = "收藏"; favorite.Margin = new Thickness(0,0,6,0); favorite.VerticalAlignment = VerticalAlignment.Center;

        actions.Children.Add(new TextBlock { Text = "支持拖入附件", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        foot.Children.Add(actions);

        composeScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White, Content = parts };
        form.Children.Add(new Border { Background = Brushes.White, BorderBrush = Pale, BorderThickness = new Thickness(1), Child = composeScroll });
    }
    FrameworkElement TitlePalette()
    {
        var row = new WrapPanel { Margin = new Thickness(0,0,0,8) };
        var label = Caption("标题高亮"); label.Margin = new Thickness(0,4,8,0); row.Children.Add(label);
        foreach (var (id,name,hex) in ReplyTitleColors.Options.Where(o=>o.Id!="pink"))
        {
            var button = EditorButton("",() => { draft.TitleColor = id.Length == 0 ? null : id; UpdateTitlePalette(); });
            button.Width = 24; button.Height = 23; button.MinHeight = 23; button.Padding = new Thickness(0);
            button.Background = id == "" ? Brushes.White : (Brush)new BrushConverter().ConvertFromInvariantString(hex)!;
            button.Foreground = id == "" ? Dark : Brushes.White;
            LabelControl(button,name); button.ToolTip = name;
            colorButtons.Add((button,id)); row.Children.Add(button);
        }
        UpdateTitlePalette(); return row;
    }
    void UpdateTitlePalette()
    {
        var selected = ReplyTitleColors.Normalize(draft.TitleColor);
        foreach (var (button,id) in colorButtons)
        {
            button.Content = selected == id ? "✓" : "";
            button.BorderBrush = selected == id ? Dark : Pale;
            button.BorderThickness = new Thickness(selected == id ? 2 : 1);
        }
    }
    List<Category> Categories() => store.Data.Categories.Concat(pendingCategories).ToList();
    void LoadSubcategories(string? selected)
    {
        var parent = major.SelectedValue as string;
        var children = Categories().Where(c => parent != null && c.ParentId == parent).ToList();
        children.Insert(0,new Category { Id = "", Name = "不选二级分类" });
        minor.ItemsSource = children;
        minor.SelectedValue = selected ?? "";
        minor.IsEnabled = children.Count > 1;
    }
    void ChooseCategory(string id)
    {
        var c = Categories().FirstOrDefault(x => x.Id == id);
        major.SelectedValue = c?.ParentId ?? c?.Id;
        if (major.SelectedIndex < 0 && major.Items.Count > 0) major.SelectedIndex = 0;
        LoadSubcategories(c?.ParentId == null ? null : c.Id);
    }
    string Signature() { Sync(); return System.Text.Json.JsonSerializer.Serialize(new { draft, pendingCategories }); }
    void ReloadCategories()
    {
        var all = Categories();
        if (isNew) { major.ItemsSource = all.Where(c => c.ParentId == null).ToList(); ChooseCategory(draft.CategoryId); return; }
        category.ItemsSource = all.Select(c => new Category { Id = c.Id, Name = c.ParentId == null ? c.Name : all.First(p => p.Id == c.ParentId).Name + " / " + c.Name }).ToList();
    }
    void AddCategory()
    {
        Sync(); var all = store.Data.Categories.Concat(pendingCategories).ToList();
        var dialog = new NewCategoryDialog(all) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result == null) return;
        pendingCategories.Add(dialog.Result); ReloadCategories(); if (isNew) ChooseCategory(dialog.Result.Id); else category.SelectedValue = dialog.Result.Id;
        status.Text = "新分类将和话术一起保存；放弃编辑不会留下新分类。";
    }
    void PasteImage()
    {
        try
        {
            var image = Clipboard.GetImage();
            if (image == null) { status.Text = "剪贴板中没有图片。请先复制图片，或使用“＋ 图片”选择文件。"; return; }
            Sync(); InsertAttachments(new[] { editorAssets.AddImage(image) }); RenderParts(); status.Text = "图片已加入，保存后生效。";
        }
        catch (Exception ex) { status.Text = "无法读取剪贴板图片：" + ex.Message; }
    }
    void ReplaceAsset(ContentPart part)
    {
        var dialog = new OpenFileDialog { Filter = part.Kind == "image" ? "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" : "所有文件|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        try { Sync(); editorAssets.Replace(draft,part,dialog.FileName); RenderParts(); status.Text = "附件已替换，保存后生效；原文件和其他话术不受影响。"; }
        catch (Exception ex) { status.Text = ex.Message; }
    }
    void Sync()
    {
        draft.Title = title.Text; draft.Tags = tags.Text; draft.CategoryId = (isNew ? (minor.SelectedValue is string sub && sub.Length > 0 ? sub : major.SelectedValue as string) : category.SelectedValue as string) ?? draft.CategoryId; draft.Favorite = favorite.IsChecked == true;
        foreach (var box in FindTextBoxes(parts)) if (box.Tag is ContentPart p) p.Text = box.Text;
    }
    static IEnumerable<TextBox> FindTextBoxes(DependencyObject parent)
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++) { var c = VisualTreeHelper.GetChild(parent,i); if (c is TextBox t) yield return t; else foreach (var x in FindTextBoxes(c)) yield return x; }
    }
    TextBox RegisterBody(TextBox box)
    {
        bodyInputs.Add(box);
        box.GotKeyboardFocus += (_,_) => lastBody = box;
        return box;
    }
    TextBox BodyForInsert() => lastBody ?? bodyInputs.FirstOrDefault() ?? AddBodySection();
    TextBox AddBodySection()
    {
        Sync(); draft.Parts.Add(new ContentPart()); RenderParts();
        composeScroll?.ScrollToBottom();
        return bodyInputs[^1];
    }
    internal void InsertInline(string value)
    {
        var box = BodyForInsert();
        var start = box.SelectionStart;
        box.SelectedText = value;
        box.Select(start + value.Length,0);
        box.Focus();
    }
    void RenderParts()
    {
        parts.Children.Clear(); bodyInputs.Clear(); lastBody = null;
        if (!isNew) { RenderReferenceParts(); return; }
        if (isNew && draft.Parts.Count == 1 && draft.Parts[0].Kind == "text")
        {
            var p = draft.Parts[0];
            var box = new TextBox { Text = p.Text, Tag = p, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(8,6,8,8), Margin = new Thickness(0), BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var grid = Prompted(RegisterBody(box),"请输入话术");
            if (composeScroll != null) grid.SetBinding(FrameworkElement.MinHeightProperty,new System.Windows.Data.Binding("ViewportHeight") { Source = composeScroll, FallbackValue = 180d });
            parts.Children.Add(grid); return;
        }
        foreach (var p in draft.Parts.ToList())
        {
            var panel = new StackPanel(); var border = new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(216,228,227)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Margin = new Thickness(3,7,3,3), Child = panel }; parts.Children.Add(border);
            var toolbar = new DockPanel(); var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right }; DockPanel.SetDock(buttons,Dock.Right); toolbar.Children.Add(buttons);
            buttons.Children.Add(Ui.Button("↑", () => Move(p,-1))); buttons.Children.Add(Ui.Button("↓", () => Move(p,1))); buttons.Children.Add(Ui.Button("移除", () => { Sync(); editorAssets.Remove(draft, p); RenderParts(); })); toolbar.Children.Add(Ui.Label(p.Kind == "text" ? "文字段" : p.Kind == "image" ? "图片" : "文件")); panel.Children.Add(toolbar);
            if (p.Kind == "text") panel.Children.Add(RegisterBody(new TextBox { Text = p.Text, Tag = p, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 105, MaxHeight = 230, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }));
            else
            {
                buttons.Children.Add(Ui.Button("替换", () => ReplaceAsset(p)));
                panel.Children.Add(Ui.Label(p.Name));
                if (p.Kind == "image") try { panel.Children.Add(new Image { Source = MainWindow.LoadBitmap(store.AssetPath(p), 350), MaxHeight = 150, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }); } catch (Exception ex) { panel.Children.Add(Ui.Label(ex.Message)); }
            }
        }
    }
    void Move(ContentPart p, int delta) { Sync(); var i = draft.Parts.IndexOf(p); var next = i + delta; if (next >= 0 && next < draft.Parts.Count) { draft.Parts.RemoveAt(i); draft.Parts.Insert(next,p); RenderParts(); } }
    void AddFiles(string kind)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = kind == "image" ? "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" : "所有文件|*.*" }; if (dialog.ShowDialog(this) == true) ImportFiles(dialog.FileNames, kind);
    }
    void InsertAttachments(IReadOnlyList<ContentPart> attachments)
    {
        if (attachments.Count == 0) return;
        if (!isNew && lastBody?.Tag is ContentPart active && draft.Parts.Contains(active))
        {
            var index = draft.Parts.IndexOf(active);
            int caret = Math.Clamp(lastBody.CaretIndex, 0, active.Text.Length);
            // Keep the original text on both sides; split only at the caret.
            if (caret == 0) { draft.Parts.InsertRange(index, attachments); return; }
            var tail = active.Text[caret..];
            active.Text = active.Text[..caret];
            draft.Parts.InsertRange(index+1, attachments);
            if (tail.Length > 0) draft.Parts.Insert(index+1+attachments.Count,new ContentPart { Text=tail });
            return;
        }
        draft.Parts.AddRange(attachments);
    }
    void ImportFiles(IEnumerable<string> paths, string? forcedKind = null)
    {
        Sync();
        var imported=new List<ContentPart>();
        foreach (var path in paths) try { var kind = forcedKind ?? (new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" }.Contains(Path.GetExtension(path).ToLowerInvariant()) ? "image" : "file"); imported.Add(editorAssets.Import(path,kind)); } catch (Exception ex) { status.Text = ex.Message; }
        InsertAttachments(imported);
        RenderParts();
    }
    void Save(bool more)
    {
        try
        {
            Sync();
            var saved = store.SaveEntry(draft, pendingCategories, insertAfterId);
            editorAssets.FinishDraft();
            pendingCategories.Clear();
            SavedId = saved.Id;
            if (!more)
            {
                committed = true;
                DialogResult = true;
                return;
            }

            if (insertAfterId != null) insertAfterId = saved.Id;
            draft = new Entry { CategoryId = saved.CategoryId, Parts = new() { new ContentPart() } };
            title.Clear(); tags.Clear(); favorite.IsChecked = false; UpdateTitlePalette();
            RenderParts(); initial = Signature();
            status.Text = "上一条已保存，可以继续新增。";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }
}
public sealed class CategoryDialog : AppDialog
{
    readonly LibraryStore store;
    readonly ListBox list = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly TextBox name = new();
    readonly ComboBox parent = new() { DisplayMemberPath = "Name", SelectedValuePath = "Id" };
    readonly Button saveChanges, deleteCategory;
    public CategoryDialog(LibraryStore store)
    {
        this.store = store; Title = "管理分类"; Width = 470; Height = 530; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(18) }; Content = root;
        var bottom = new StackPanel(); DockPanel.SetDock(bottom,Dock.Bottom); root.Children.Add(bottom); bottom.Children.Add(Ui.Label("名称")); bottom.Children.Add(name); bottom.Children.Add(Ui.Label("上级分类（最多两级）")); bottom.Children.Add(parent);
        var buttons = new WrapPanel(); bottom.Children.Add(buttons);
        buttons.Children.Add(Ui.Button("新建", () => Act(() => { var value = CleanName(); var c = new Category { Name = value, ParentId = parent.SelectedValue as string == "none" ? null : parent.SelectedValue as string }; store.Change(d => d.Categories.Add(c)); Reload(c.Id); })));
        saveChanges = Ui.Button("保存修改", () => Act(() => { var id = list.SelectedValue as string; if (id == null) return; var value = CleanName(); store.Change(d => { var c = d.Categories.First(x => x.Id == id); c.Name = value; c.ParentId = parent.SelectedValue as string == "none" ? null : parent.SelectedValue as string; }); Reload(id); }));
        buttons.Children.Add(saveChanges);
        deleteCategory = Ui.Button("删除空分类", () => Act(() =>
        {
            var id = list.SelectedValue as string;
            if (id == null) return;
            var category = store.Data.Categories.FirstOrDefault(c => c.Id == id);
            if (category == null) return;
            var answer = MessageBox.Show(this, $"确定删除空分类“{store.CategoryName(id)}”吗？此操作不能撤销。", "删除分类", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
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
        roots.AddRange(store.Data.Categories.Where(c => c.ParentId == null));
        parent.ItemsSource = roots;
        list.ItemsSource = store.Data.Categories.Select(c => new Category { Id = c.Id, Name = store.CategoryName(c.Id) }).ToList();
        list.SelectedValue = selectedId;
        UpdateSelection();
        if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
    }
}
public sealed class SettingsDialog : AppDialog
{
    public SettingsDialog(LibraryStore store, Action? importText = null, Action? exportText = null, Action? backup = null, Action? restore = null, string initialPage = "常用设置")
    {
        Title = "设置"; Width = 588; Height = 594; MinWidth = 530; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowStyle = WindowStyle.None;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this,new System.Windows.Shell.WindowChrome { CaptionHeight=32, ResizeBorderThickness=new Thickness(4), GlassFrameThickness=new Thickness(0) });
        Brush green = new SolidColorBrush(Color.FromRgb(0,174,80)), paper = new SolidColorBrush(Color.FromRgb(243,243,243)),
            edge = new SolidColorBrush(Color.FromRgb(195,213,216)), selected = new SolidColorBrush(Color.FromRgb(178,67,13));
        var root = new DockPanel { Background=paper };
        Content = new Border { BorderBrush=green, BorderThickness=new Thickness(1), Child=root };
        var title = new DockPanel { Height=32, Background=green };
        DockPanel.SetDock(title,Dock.Top); root.Children.Add(title);
        foreach (var (glyph,name,action) in new (string,string,Action)[] { ("×","关闭",Close), ("−","最小化",()=>WindowState=WindowState.Minimized) })
        {
            var button = new Button { Content=glyph, Background=green, Foreground=Brushes.White, BorderThickness=new Thickness(0), Padding=new Thickness(0), Margin=new Thickness(0), Width=25 };
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button,true);
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            button.Click += (_,_)=>action(); DockPanel.SetDock(button,Dock.Right); title.Children.Add(button);
        }
        title.Children.Add(new TextBlock { Text="设置", Foreground=Brushes.White, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(11,0,0,0) });
        var rail = new StackPanel { Margin=new Thickness(5,4,5,4) };
        var left = new Border { Width=98, BorderThickness=new Thickness(0,0,1,0), BorderBrush=edge, Child=rail };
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
                pair.Value.Foreground=active ? selected : Brushes.Black;
                pair.Value.FontWeight=active ? FontWeights.SemiBold : FontWeights.Normal;
                System.Windows.Automation.AutomationProperties.SetItemStatus(pair.Value,active ? "当前页" : "");
            }
        }
        StackPanel Page(string name)
        {
            var p = new StackPanel(); pages.Add(name,p);
            p.Children.Add(new TextBlock { Text=name, FontWeight=FontWeights.SemiBold, Margin=new Thickness(0,0,0,4) });
            var b = new Button { Content=name, Background=paper, Foreground=Brushes.Black, BorderThickness=new Thickness(0),
                Padding=new Thickness(2,6,2,6), Margin=new Thickness(0,1,0,1) };
            b.Click += (_,_)=>ShowPage(name); rail.Children.Add(b); buttons.Add(name,b); return p;
        }
        void Field(StackPanel p,string label,FrameworkElement field)
        {
            p.Children.Add(Ui.Label(label)); field.Width=255; field.HorizontalAlignment=HorizontalAlignment.Left;
            System.Windows.Automation.AutomationProperties.SetName(field,label); p.Children.Add(field);
        }
        void ActionButton(StackPanel p,string name,Action? action)
        {
            if (action==null) return;
            var b=Ui.Button(name,()=>{Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,action); Close();},true);
            b.HorizontalAlignment=HorizontalAlignment.Left; p.Children.Add(b);
        }

        var s=store.Data.Settings;
        string[] clickValues={"preview","copy","fill"};
        var common=Page("常用设置");
        var click=new ComboBox { ItemsSource=new[]{"仅预览","复制文字","填入聊天框（不发送）"}, SelectedIndex=Array.IndexOf(clickValues,s.DoubleClickAction) };
        Field(common,"双击话术时",click);
        var send=new CheckBox { Content="开启直接发送（仅限已验收的本地测试会话）", IsChecked=s.DirectSend, Margin=new Thickness(4,14,4,4) };
        common.Children.Add(send); common.Children.Add(Ui.Label("微信、企业微信、钉钉请先填入草稿并核对，再手动发送。"));
        var ui=Page("界面设置");
        var theme=new ComboBox { ItemsSource=new[]{"经典绿（默认）","玻璃黏土 · 奶莓薄荷"}, SelectedIndex=Preferences.NormalizeTheme(s.Theme)==Preferences.ClayGlassTheme ? 1 : 0 };
        var font=new ComboBox { ItemsSource=new double[]{12,13,14,16,18,20}, SelectedItem=s.FontSize };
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
        if (importText!=null || restore!=null)
        {
            var p=Page("导入数据"); p.Children.Add(Ui.Label("导入 Excel / CSV 文字表格，或从备份恢复话术与附件。恢复前会保留现有资料的备份。"));
            ActionButton(p,"导入文字表格",importText); ActionButton(p,"从完整备份恢复",restore);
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
        about.Children.Add(Ui.Label("个人话术助手 · 本地版"));
        about.Children.Add(Ui.Label("版本 "+(typeof(SettingsDialog).Assembly.GetName().Version?.ToString(3) ?? "未知")));
        var open=Ui.Button("打开资料保存位置",()=>{
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(store.Root){UseShellExecute=true}); }
            catch(Exception ex){Ui.Error(this,ex);}
        });
        open.HorizontalAlignment=HorizontalAlignment.Left; about.Children.Add(open);

        footer.Children.Add(Ui.Button("取消",Close));
        footer.Children.Add(Ui.Button("保存设置",()=>{
            try
            {
                if(!DesktopLink.ParseHotkey(toggle.Text,out var tm,out var tk) || !DesktopLink.ParseHotkey(search.Text,out var sm,out var sk))
                { ShowPage("快捷键"); throw new InvalidOperationException("快捷键格式不正确。"); }
                if(tm==sm && tk==sk) { ShowPage("快捷键"); throw new InvalidOperationException("两个快捷键不能相同。"); }
                store.Change(d=>{
                    d.Settings.Side=side.SelectedIndex==0 ? "right" : "left";
                    d.Settings.AutoAttach=follow.IsChecked==true;
                    d.Settings.ShowSearchBox=showSearch.IsChecked==true;
                    d.Settings.CategoryRailHeight=railHeight.Value;
                    d.Settings.FontSize=font.SelectedItem is double v ? v : s.FontSize;
                    d.Settings.Theme=theme.SelectedIndex==1 ? Preferences.ClayGlassTheme : Preferences.GreenTheme;
                    d.Settings.DirectSend=send.IsChecked==true;
                    d.Settings.DoubleClickAction=click.SelectedIndex>=0 ? clickValues[click.SelectedIndex] : "preview";
                    d.Settings.ToggleHotkey=toggle.Text; d.Settings.SearchHotkey=search.Text;
                });
                DialogResult=true;
            }
            catch(Exception ex){ Ui.Error(this,ex); }
        },true));
        ShowPage(buttons.ContainsKey(initialPage)?initialPage:"常用设置");
    }
}
