using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace ReplyMate;

public sealed record SpeechGroupHeader(Category Category,bool Expanded)
{
    public string Name => Category.Name;
    public string Arrow => Expanded ? "▾" : "▸";
}
public sealed class SpeechTitleBrush : IValueConverter
{
    public bool IsInk { get; set; }
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture) => For(value as string, IsInk);
    internal static Brush For(string? id, bool ink)
    {
        var hex = ReplyTitleColors.BackgroundHex(id);
        if (hex == null && !ink) return Brushes.Transparent;
        if (hex != null && ink) return ReplyTitleColors.UseWhiteInk(hex) ? Brushes.White : Brushes.Black;
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex ?? ReplyTitleColors.Hex(null)));
        brush.Freeze();
        return brush;
    }
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture) => throw new NotSupportedException();
}
public partial class MainWindow
{
    string? groupScope;
    readonly HashSet<string> expandedGroups=new();
    bool dragInProgress;
    Point dragStart;
    object? dragItem;
    string[] ShortcutConflicts=Array.Empty<string>();
    readonly System.Windows.Threading.DispatcherTimer hoverPause=new() { Interval=TimeSpan.FromMilliseconds(650) };
    Entry? hoverEntry;
    Point hoverPoint;

    void SetupOptimizationInteractions()
    {
        SetupSidebarShell();
        UpdateSearchVisibility(); UpdateWindowToggles();
        hoverPause.Tick+=(_,_)=>ShowHoverCard();
        Closing+=(_,_)=>StopHover();
        EntryList.MouseLeave+=(_,_)=>StopHover();
        EntryList.PreviewMouseDown+=(_,_)=>StopHover();
        EntryList.PreviewMouseWheel+=(_,_)=>StopHover();
        EntryList.PreviewMouseMove+=(_,e)=>TrackHover(ItemAt(e.OriginalSource as DependencyObject) as Entry,e.GetPosition(EntryList));
        EntryList.PreviewMouseUp+=(_,e)=>TrackHover(ItemAt(e.OriginalSource as DependencyObject) as Entry,e.GetPosition(EntryList));
        HistoryBackdrop.MouseLeftButtonDown+=(_,e)=>{CloseHistory();e.Handled=true;};
        SearchBox.PreviewMouseLeftButtonUp+=(_,_)=>ShowSearchHistory();
        PreviewMouseDown+=(_,e)=>{ if(SearchHistoryOverlay.Visibility==Visibility.Visible&&!SearchHistoryOverlay.IsMouseOver&&FindVisualAncestor<TextBox>(e.OriginalSource as DependencyObject)!=SearchBox)CloseHistory(); };
        Deactivated+=(_,_)=>CloseHistory();
        SearchBox.LostKeyboardFocus+=(_,_)=>RememberCurrentSearch();
        SearchBox.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter) { RememberCurrentSearch(); CloseHistory(); }
            else if(e.Key==Key.Escape&&SearchHistoryOverlay.Visibility==Visibility.Visible) { CloseHistory(); e.Handled=true; }
        };
        PreviewKeyDown+=async (_,e)=>{
            if(e.Handled||e.IsRepeat||modal||SearchBox.IsKeyboardFocusWithin||Keyboard.Modifiers==ModifierKeys.None)return;
            Key pressed=e.Key==Key.System?e.SystemKey:e.Key;
            var mods=Keyboard.Modifiers;
            var wanted=(mods.HasFlag(ModifierKeys.Control)?2u:0u)|(mods.HasFlag(ModifierKeys.Alt)?1u:0u)|(mods.HasFlag(ModifierKeys.Shift)?4u:0u)|(mods.HasFlag(ModifierKeys.Windows)?8u:0u);
            var entry=store.Data.Entries.FirstOrDefault(x=>x.DeletedAt==null&&x.Shortcut is string shortcut&&DesktopLink.ParseHotkey(shortcut,out var m,out var k)&&(m&7u)==wanted&&k==(uint)KeyInterop.VirtualKeyFromKey(pressed));
            if(entry==null)return;
            e.Handled=true;
            GroupForCategory(entry.CategoryId);
            SearchBox.Clear(); RefreshCategories(entry.CategoryId); Refresh(entry.Id);
            await FillFromList();
        };
        EntryList.PreviewMouseLeftButtonDown+=(_,e)=>{
            dragItem=ItemAt(e.OriginalSource as DependencyObject);
            dragStart=e.GetPosition(EntryList);
        };
        EntryList.PreviewMouseLeftButtonUp+=(_,e)=>{
            var previous=dragItem; dragItem=null;
            if(!dragInProgress&&previous is SpeechGroupHeader header&&ItemAt(e.OriginalSource as DependencyObject) is SpeechGroupHeader up&&up.Category.Id==header.Category.Id)
            {
                if(!expandedGroups.Add(header.Category.Id))expandedGroups.Remove(header.Category.Id);
                Refresh(); e.Handled=true;
            }
        };
        EntryList.PreviewMouseMove+=(_,e)=>{
            if(dragInProgress||e.LeftButton!=MouseButtonState.Pressed||dragItem==null||SearchBox.Text.Length>0||CurrentCategory is "trash" or "recent")return;
            var point=e.GetPosition(EntryList);
            if(Math.Abs(point.X-dragStart.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(point.Y-dragStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            if(dragItem is Entry entry&&entry.DeletedAt!=null)return;
            if(dragItem is not Entry&&dragItem is not SpeechGroupHeader)return;
            dragInProgress=true; var payload=dragItem; dragItem=null;
            try { DragDrop.DoDragDrop(EntryList,new DataObject("QuickHelper.InternalSort",payload),DragDropEffects.Move); }
            finally { dragInProgress=false; }
        };
        EntryList.AllowDrop=true;
        EntryList.DragOver+=(_,e)=>{ e.Effects=CanDropSort(e)?DragDropEffects.Move:DragDropEffects.None; e.Handled=true; };
        EntryList.Drop+=(_,e)=>{
            if(!CanDropSort(e))return;
            var container=ItemsControl.ContainerFromElement(EntryList,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(container==null)return;
            var after=e.GetPosition(container).Y>=container.ActualHeight/2;
            var item=e.Data.GetData("QuickHelper.InternalSort");
            Guard(()=>{
                if(item is Entry entry&&container.Content is Entry anchor)
                { if(store.ReorderEntry(entry.Id,anchor.Id,after))Refresh(entry.Id); }
                else if(item is SpeechGroupHeader one&&container.Content is SpeechGroupHeader two)
                { if(store.ReorderCategory(one.Category.Id,two.Category.Id,after))Refresh(); }
            });
            e.Handled=true;
        };
        CategoryRail.ContextMenu=ThemedMenu();
        CategoryRail.ContextMenuOpening+=(_,e)=>{
            if(FindVisualAncestor<ToggleButton>(e.OriginalSource as DependencyObject)!=null)return;
            var menu=CategoryRail.ContextMenu; menu.Items.Clear(); BuildPrimaryBlankMenu(menu);
        };
    }
    static T? FindVisualAncestor<T>(DependencyObject? node) where T:DependencyObject
    {
        while(node!=null)
        {
            if(node is T t)return t;
            node=node is Visual||node is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }
    object? ItemAt(DependencyObject? source)=>source==null?null:(ItemsControl.ContainerFromElement(EntryList,source)as ListBoxItem)?.Content;
    bool CanDropSort(DragEventArgs e)
    {
        if(!dragInProgress||!e.Data.GetDataPresent("QuickHelper.InternalSort"))return false;
        var item=e.Data.GetData("QuickHelper.InternalSort"); var anchor=ItemAt(e.OriginalSource as DependencyObject);
        return item is Entry a&&anchor is Entry b&&a.Id!=b.Id&&a.CategoryId==b.CategoryId||
            item is SpeechGroupHeader x&&anchor is SpeechGroupHeader y&&x.Category.Id!=y.Category.Id&&x.Category.ParentId==y.Category.ParentId;
    }
    void TrackHover(Entry? entry,Point position)
    {
        if(showPreview||dragInProgress||Mouse.LeftButton==MouseButtonState.Pressed||Mouse.RightButton==MouseButtonState.Pressed||entry==null) { StopHover();return; }
        if(hoverEntry?.Id==entry.Id&&(HoverPreviewLayer.Children.Count>0||(hoverPoint-position).Length<4))return;
        StopHover();hoverEntry=entry;hoverPoint=position;hoverPause.Start();
    }
    void StopHover()
    {
        hoverPause.Stop();hoverEntry=null;HoverPreviewLayer.Children.Clear();
    }
    void ShowHoverCard()
    {
        hoverPause.Stop();
        var entry=hoverEntry;
        if(entry==null||!EntryList.IsMouseOver||showPreview||dragInProgress||EntryList.ContextMenu?.IsOpen==true||SearchHistoryOverlay.Visibility==Visibility.Visible)return;
        var card=CreateHoverCard(entry);
        var w=card.Width;
        card.Measure(new Size(w,Math.Max(50,EntryList.ActualHeight-6)));
        var h=card.DesiredSize.Height;
        Canvas.SetLeft(card,Math.Clamp(hoverPoint.X+7,0,Math.Max(0,EntryList.ActualWidth-w-3)));
        Canvas.SetTop(card,Math.Clamp(hoverPoint.Y+14+h>EntryList.ActualHeight?hoverPoint.Y-h-7:hoverPoint.Y+14,0,Math.Max(0,EntryList.ActualHeight-h)));
        HoverPreviewLayer.Children.Add(card);
    }
    internal Border CreateHoverCard(Entry entry)
    {
        var title=new TextBlock { Text=entry.Title,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,4),
            HorizontalAlignment=HorizontalAlignment.Left, Background=SpeechTitleBrush.For(entry.TitleColor,false),
            Foreground=SpeechTitleBrush.For(entry.TitleColor,true) };
        var panel=new StackPanel { Margin=new Thickness(6) }; panel.Children.Add(title);
        foreach(var part in entry.Parts)
        {
            if(part.Kind=="text")panel.Children.Add(new TextBlock { Text=part.Text, TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,3) });
            else if(part.Kind=="image")
            {
                try{ panel.Children.Add(new Image { Source=LoadBitmap(store.AssetPath(part),320),MaxWidth=148,MaxHeight=94,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,3,0,4) });}
                catch{ panel.Children.Add(new TextBlock { Text="图片不可用："+part.Name }); }
            }
            else panel.Children.Add(new TextBlock { Text="附件："+part.Name,TextWrapping=TextWrapping.Wrap });
        }
        var w=Math.Min(310,Math.Max(140,EntryList.ActualWidth-20));
        var card=new Border { Child=new ScrollViewer { Content=panel,MaxHeight=Math.Min(460,Math.Max(50,EntryList.ActualHeight-16)),VerticalScrollBarVisibility=ScrollBarVisibility.Hidden },
            Width=w,Background=ThemeResources.BrushFor(this,"MenuPaper"),BorderBrush=ThemeResources.BrushFor(this,"MenuEdge"),
            BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(7) };
        TextElement.SetForeground(card,ThemeResources.BrushFor(this,"WindowInk"));
        return card;
    }
    void UpdateSearchVisibility()
    {
        var shown=store.Data.Settings.ShowSearchBox;
        BottomSearch.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        SearchEye.Content=shown?"\uE890":"\uED1A";
        SearchEye.ToolTip=shown?"隐藏搜索框":"显示搜索框";
        if(!shown)CloseHistory();
    }
    void SearchEye_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        var was=store.Data.Settings.ShowSearchBox;
        store.Change(d=>d.Settings.ShowSearchBox=!was);
        if(was) { RememberCurrentSearch(); SearchBox.Clear(); }
        UpdateSearchVisibility();
    });
    void FocusSearch()
    {
        if(BottomSearch.Visibility!=Visibility.Visible) { store.Change(d=>d.Settings.ShowSearchBox=true); UpdateSearchVisibility(); }
        SearchBox.Focus(); ShowSearchHistory();
    }
    void RememberCurrentSearch()
    {
        var word=SearchBox.Text.Trim();
        if(word.Length==0)return;
        var history=store.Data.Settings.SearchHistory;
        if(history.Count>0&&history[0]==word)return;
        store.Change(d=>{
            d.Settings.SearchHistory.RemoveAll(s=>s.Equals(word,StringComparison.CurrentCultureIgnoreCase));
            d.Settings.SearchHistory.Insert(0,word);
            if(d.Settings.SearchHistory.Count>28)d.Settings.SearchHistory.RemoveRange(28,d.Settings.SearchHistory.Count-28);
        });
    }
    void CloseHistory()=>SearchHistoryOverlay.Visibility=Visibility.Collapsed;
    void ShowSearchHistory()
    {
        if(BottomSearch.Visibility!=Visibility.Visible||SearchHistoryOverlay.Visibility==Visibility.Visible)return;
        if (showPreview) SetPreviewVisible(false);
        StopHover(); var words=store.Data.Settings.SearchHistory;
        var shell=new Border { BorderBrush=ThemeResources.BrushFor(this,"MenuEdge"),BorderThickness=new Thickness(1), Background=ThemeResources.BrushFor(this,"MenuPaper") };
        var panel=new StackPanel { Margin=new Thickness(6) };
        panel.Resources[typeof(Button)]=(Style)FindResource("SurfaceButton");
        shell.Child=new ScrollViewer { Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        var top=new DockPanel(); panel.Children.Add(top);
        var clear=Ui.Button("清空",()=>Guard(()=>{store.Change(d=>d.Settings.SearchHistory.Clear());CloseHistory();}));
        clear.IsEnabled=words.Count>0; clear.Padding=new Thickness(5,1,5,1); DockPanel.SetDock(clear,Dock.Right);top.Children.Add(clear);
        top.Children.Add(new TextBlock {Text="搜索记录",Foreground=ThemeResources.BrushFor(this,"WindowInk"),VerticalAlignment=VerticalAlignment.Center});
        var chips=new WrapPanel(); panel.Children.Add(chips);
        if(words.Count==0)chips.Children.Add(new TextBlock { Text="暂无搜索记录",Margin=new Thickness(4) });
        foreach(var word in words)
        {
            var chip=Ui.Button(word,()=>{SearchBox.Text=word;SearchBox.CaretIndex=word.Length;RememberCurrentSearch();CloseHistory();});
            chip.Padding=new Thickness(5,2,5,2); chip.MaxWidth=290; chip.ToolTip=word;
            chips.Children.Add(chip);
        }
        HistoryCard.Content=shell; SearchHistoryOverlay.Visibility=Visibility.Visible;
    }
    void UpdateWindowToggles()
    {
        AttachToggleButton.Content=target!=null?"\uE71B":"\uE8A7";
        AttachToggleButton.ToolTip=target!=null?"关闭吸附":"开启吸附";
        PinButton.Content=Topmost?"\uE77A":"\uE718"; PinButton.ToolTip=Topmost?"取消置顶":"窗口置顶";
    }
    void AttachToggle_Click(object sender,RoutedEventArgs e)
    {
        if(target!=null){Detach_Click(sender,e);return;}
        Bind_Click(sender,e);
        UpdateWindowToggles();
    }

    IEnumerable<Category> CurrentScopeCategories()
    {
        var ids=store.Data.Categories.Where(c=>c.ParentId==null&&c.GroupId==groupScope).Select(c=>c.Id).ToHashSet();
        return store.Data.Categories.Where(c=>ids.Contains(c.ParentId??c.Id));
    }
    IEnumerable<Entry> FilterScope(IEnumerable<Entry> entries)
    {
        var scope=CurrentScopeCategories().Select(c=>c.Id).ToHashSet();
        return entries.Where(e=>scope.Contains(e.CategoryId));
    }
    IEnumerable<object> ComposeVisibleEntries(List<Entry> entries)
    {
        var selected=store.Data.Categories.FirstOrDefault(c=>c.Id==CurrentCategory);
        if(selected==null||selected.ParentId!=null||SearchBox.Text.Length>0) return entries;
        var children=store.Data.Categories.Where(c=>c.ParentId==selected.Id).ToArray();
        if(children.Length==0)return entries;
        var rows=new List<object>();
        foreach(var child in children)
        {
            var open=expandedGroups.Contains(child.Id); rows.Add(new SpeechGroupHeader(child,open));
            if(open)rows.AddRange(entries.Where(e=>e.CategoryId==child.Id));
        }
        rows.AddRange(entries.Where(e=>e.CategoryId==selected.Id));
        return rows;
    }
    string? SelectedRootId()
    {
        var c=store.Data.Categories.FirstOrDefault(x=>x.Id==CurrentCategory);
        return c?.ParentId??c?.Id;
    }
    string EnsureCategoryForNewEntry()
    {
        var picked=store.Data.Categories.FirstOrDefault(c=>c.Id==CurrentCategory)??CurrentScopeCategories().FirstOrDefault();
        if(picked!=null)return picked.Id;
        var c=new Category { Name="常用话术",GroupId=groupScope };
        store.Change(d=>d.Categories.Add(c)); RefreshCategories(c.Id); return c.Id;
    }
    void GroupForCategory(string id)
    {
        var cat=store.Data.Categories.FirstOrDefault(c=>c.Id==id);
        var top=cat?.ParentId==null?cat:store.Data.Categories.FirstOrDefault(c=>c.Id==cat.ParentId);
        groupScope=top?.GroupId;
    }
    void ConfigureScopeControl()
    {
        var group = store.Data.Groups.FirstOrDefault(g => g.Id == groupScope);
        if (group == null) groupScope = null;
        ManageButton.ToolTip = group == null ? "切换分组及管理资料" : $"当前分组：{group.Name} · 切换分组及管理资料";
    }
    internal void AddGroupChoices(ContextMenu menu)
    {
        if (store.Data.Groups.Count == 0) return;
        var choices = new MenuItem { Header="切换分组" };
        void Choice(string? id, string name)
        {
            var item = new MenuItem { Header=name, IsChecked=id == groupScope };
            item.Click += (_, _) => Guard(() => {
                groupScope=id; SearchBox.Clear(); RefreshCategories("all"); Refresh();
            });
            choices.Items.Add(item);
        }
        Choice(null, "本机话术");
        foreach (var group in store.Data.Groups) Choice(group.Id, group.Name);
        if (store.Data.Groups.FirstOrDefault(g=>g.Id==groupScope) is SpeechGroup active)
        {
            choices.Items.Add(new Separator());
            AddMenu(choices,"删除当前分组",()=>{
                if(MessageBox.Show(this,$"删除分组「{active.Name}」？组内分类和话术会移回本机话术，不删除内容。","删除分组",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                store.DeleteGroupKeepingEntries(active.Id);
                groupScope=null; RefreshCategories("all"); Refresh();
            });
        }
        menu.Items.Add(choices);
        menu.Items.Add(new Separator());
    }

    void AddMenu(ItemsControl parent,string label,Action action,bool enabled=true)
    { var item=new MenuItem { Header=label,IsEnabled=enabled }; item.Click+=(_,_)=>Guard(action); parent.Items.Add(item); }
    void AddEntryDestinations(ItemsControl parent,Entry entry,bool copying)
    {
        var menu=new MenuItem { Header=copying?"复制到其它分类":"移动到其它分类" };
        foreach(var cat in CurrentScopeCategories().Where(c=>c.Id!=entry.CategoryId))
        {
            AddMenu(menu,store.CategoryName(cat.Id),()=>{
                if(copying){var copy=LibraryStore.Clone(entry);copy.Id=Guid.NewGuid().ToString("N");copy.CategoryId=cat.Id;copy.Shortcut=null;copy.Order=store.Data.Entries.Count;store.Change(d=>d.Entries.Add(copy));}
                else store.Change(d=>d.Entries.First(x=>x.Id==entry.Id).CategoryId=cat.Id);
                Refresh();
            });
        }
        menu.IsEnabled=menu.Items.Count>0; parent.Items.Add(menu);
    }
    async void CopyMenuEntry(Entry entry)
    {
        if(entry.Parts.Count==1&&entry.Parts[0].Kind!="text")
        {
            await GuardAsync(async()=>{await CopyPart(entry.Parts[0]);Status("附件已复制。");}); return;
        }
        if(entry.Parts.Any(p=>p.Kind!="text"))
        {
            // Clipboard supports one payload at a time: preserve the explicit per-part operation.
            var menu=ThemedMenu(); menu.Placement=PlacementMode.MousePoint;
            for(int i=0;i<entry.Parts.Count;i++)
            {
                var part=entry.Parts[i]; var item=new MenuItem { Header=(i+1)+" · "+(part.Kind=="text"?"文字":part.Name) };
                item.Click+=async (_,_)=>await GuardAsync(async()=>{await CopyPart(part);Status("已复制这一段。");}); menu.Items.Add(item);
            }
            menu.IsOpen=true; return;
        }
        await CopySelected();
    }
    void EditEntryShortcut(Entry entry)
    {
        if(!TryEditShortcut(this,store,entry,out var value))return;
        store.Change(d=>d.Entries.First(x=>x.Id==entry.Id).Shortcut=value); Refresh(entry.Id);
    }
    internal static bool TryEditShortcut(Window owner,LibraryStore store,Entry entry,out string? result)
    {
        result=null;
        var value=InputValue(owner,"自定义快捷键","快捷小助手窗口内生效，仅填入，不发送。留空则清除。",entry.Shortcut??"");
        if(value==null)return false;
        value=value.Trim();
        if(value.Length>0)
        {
            if(!DesktopLink.ParseHotkey(value,out var m,out var k)||m==0)throw new InvalidOperationException("请输入带修饰键的快捷键，例如 Ctrl+2。");
            var shared = new[]{store.Data.Settings.ToggleHotkey,store.Data.Settings.SearchHotkey,"Ctrl+F","Ctrl+N"}
                .Concat(store.Data.Entries.Where(x=>x.Id!=entry.Id&&x.DeletedAt==null).Select(x=>x.Shortcut??""));
            if(shared.Any(s=>DesktopLink.ParseHotkey(s,out var m2,out var k2)&&m==m2&&k==k2))
                throw new InvalidOperationException("该快捷键已被使用，请换一个。");
        }
        result=value.Length==0?null:value; return true;
    }
    string? InputValue(string heading,string hint,string initial)=>InputValue(this,heading,hint,initial);
    static string? InputValue(Window owner,string heading,string hint,string initial)
    {
        var dialog=new AppDialog { Owner=owner,Title=heading,Width=390,Height=190,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var dock=new DockPanel { Margin=new Thickness(14) };
        var label=Ui.Label(hint); DockPanel.SetDock(label,Dock.Top);dock.Children.Add(label);
        var box=new TextBox { Text=initial,Height=35,VerticalAlignment=VerticalAlignment.Top };
        var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
        var cancel=Ui.Button("取消",()=>dialog.DialogResult=false);cancel.IsCancel=true;actions.Children.Add(cancel);
        var save=Ui.Button("确定",()=>dialog.DialogResult=true,true);save.IsDefault=true;actions.Children.Add(save);
        DockPanel.SetDock(actions,Dock.Bottom);dock.Children.Add(actions);dock.Children.Add(box);dialog.Content=dock;
        dialog.Loaded+=(_,_)=>{box.Focus();box.SelectAll();};
        return dialog.ShowDialog()==true?box.Text:null;
    }
    string? ChooseParentForNewCategory()
    {
        if(SelectedRootId() is string current)return current;
        var roots=CurrentScopeCategories().Where(c=>c.ParentId==null).ToList();
        if(roots.Count<=1)return roots.FirstOrDefault()?.Id;
        var d=new AppDialog{Owner=this,Title="选择一级分类",Width=360,Height=180,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
        var panel=new StackPanel{Margin=new Thickness(15)};d.Content=panel;
        var box=new ComboBox{ItemsSource=roots,DisplayMemberPath="Name",SelectedIndex=0,SelectedValuePath="Id"};
        panel.Children.Add(box);panel.Children.Add(Ui.Button("确定",()=>d.DialogResult=true,true));
        return d.ShowDialog()==true?box.SelectedValue as string:null;
    }
    void NewCategoryUnder(string? parentId)
    {
        var name=InputValue(parentId==null?"新增一级分类":"新增二级分类","分类名称","")?.Trim();
        if(string.IsNullOrEmpty(name))return;
        if(CurrentScopeCategories().Any(c=>c.ParentId==parentId&&c.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("当前层级已存在同名分类。");
        var cat=new Category { Name=name,ParentId=parentId,GroupId=groupScope };
        store.Change(d=>d.Categories.Add(cat)); RefreshCategories(parentId??cat.Id); Refresh();
    }
    void RenameCategory(Category c)
    {
        var name=InputValue("重命名","分类名称",c.Name)?.Trim();
        if(string.IsNullOrEmpty(name)||name==c.Name)return;
        if(CurrentScopeCategories().Any(x=>x.Id!=c.Id&&x.ParentId==c.ParentId&&x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("当前层级已存在同名分类。");
        store.Change(d=>d.Categories.First(x=>x.Id==c.Id).Name=name); RefreshCategories(); Refresh();
    }
    void RemoveCategory(Category c,bool preserve)
    {
        int count=store.EntriesInCategory(c.Id).Count;
        var title=preserve?"删除分类但保留话术":"删除分类";
        string body=preserve?"将分类下的内容移到上级或本机保留分类，继续？":
            count>0?$"删除分类「{c.Name}」并把 {count} 条话术移到回收站？":"删除这个空分类？";
        if(MessageBox.Show(this,body,title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var fallback=store.DeleteCategoryKeepingEntries(c.Id,trashEntries:!preserve);
        expandedGroups.Remove(c.Id); RefreshCategories(fallback); Refresh();
    }
    void SortCategories(string? parent)
    {
        var dialog=new AppDialog { Owner=this,Title=parent==null?"快速排序一级分类":"快速排序二级分类",Width=380,Height=370,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var dock=new DockPanel { Margin=new Thickness(13) }; var buttons=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
        var list=new ListBox { DisplayMemberPath="Name", SelectionMode=SelectionMode.Single };
        var original=CurrentScopeCategories().Where(x=>x.ParentId==parent).ToList(); var order=original.ToList();
        void Show(int index){list.ItemsSource=null;list.ItemsSource=order;list.SelectedIndex=index;}
        void Move(int delta){int i=list.SelectedIndex,j=i+delta;if(i>=0&&j>=0&&j<order.Count){(order[i],order[j])=(order[j],order[i]);Show(j);}}
        buttons.Children.Add(Ui.Button("上移",()=>Move(-1)));buttons.Children.Add(Ui.Button("下移",()=>Move(1)));
        buttons.Children.Add(Ui.Button("取消",()=>dialog.DialogResult=false));buttons.Children.Add(Ui.Button("确定",()=>dialog.DialogResult=true,true));
        DockPanel.SetDock(buttons,Dock.Bottom);dock.Children.Add(buttons);dock.Children.Add(list);dialog.Content=dock;Show(order.Count>0?0:-1);
        if(dialog.ShowDialog()!=true||original.Select(x=>x.Id).SequenceEqual(order.Select(x=>x.Id)))return;
        store.Change(d=>{
            var positions=d.Categories.Select((c,i)=>(c,i)).Where(z=>original.Any(x=>x.Id==z.c.Id)).Select(z=>z.i).ToArray();
            var all=d.Categories.ToDictionary(x=>x.Id);
            for(int i=0;i<positions.Length;i++)d.Categories[positions[i]]=all[order[i].Id];
        });RefreshCategories();Refresh();
    }
    void BuildPrimaryBlankMenu(ContextMenu menu)
    {
        AddMenu(menu,"新增同级分类",()=>NewCategoryUnder(null));
        AddMenu(menu,"重命名",()=>{},false); AddMenu(menu,"删除",()=>{},false); menu.Items.Add(new Separator());
        AddMenu(menu,"复制到",()=>{},false);AddMenu(menu,"移动到",()=>{},false);
        AddMenu(menu,"快速排序一级分类",()=>SortCategories(null));menu.Items.Add(new Separator());
        AddMenu(menu,"新增二级分类",()=>{},false);AddMenu(menu,"新增话术",()=>{},false);
    }
    void WireCategoryTab(ToggleButton tab,string id)
    {
        var cat=store.Data.Categories.FirstOrDefault(c=>c.Id==id);
        if(cat?.BackgroundColor is string custom)
            try{tab.Background=(Brush)new BrushConverter().ConvertFromInvariantString(custom)!;}catch(FormatException){}
        var menu=ThemedMenu();tab.ContextMenu=menu;
        menu.Opened+=(_,_)=>{
            menu.Items.Clear();
            if(cat==null){BuildPrimaryBlankMenu(menu);return;}
            var current=store.Data.Categories.FirstOrDefault(x=>x.Id==id); if(current==null)return;
            AddMenu(menu,"新增话术",()=>Edit(null,categoryOverride:id));AddMenu(menu,"新增二级分类",()=>NewCategoryUnder(id));
            AddMenu(menu,"新增同级分类",()=>NewCategoryUnder(null));AddMenu(menu,"重命名",()=>RenameCategory(current));
            AddMenu(menu,"删除",()=>RemoveCategory(current,false));AddMenu(menu,"快速排序一级分类",()=>SortCategories(null));
            AddCategoryDestinations(menu,current,true);AddCategoryDestinations(menu,current,false);
            AddMenu(menu,"导出该一级分类的话术",()=>ExportCategory(id));
            AddMenu(menu,"设置一级分类背景色",()=>ChangeCategoryColor(current));
            AddMenu(menu,"设置一级分类区域高度",()=>ChangeCategoryRailHeight());
        };
    }
    void BuildSecondaryMenu(ContextMenu menu,Category c)
    {
        AddMenu(menu,"新增话术",()=>Edit(null,categoryOverride:c.Id));
        AddMenu(menu,"新增同级分类",()=>NewCategoryUnder(c.ParentId));
        AddMenu(menu,"重命名",()=>RenameCategory(c));AddMenu(menu,"删除",()=>RemoveCategory(c,false));
        AddMenu(menu,"删除但保留话术",()=>RemoveCategory(c,true));
        AddCategoryDestinations(menu,c,true);AddCategoryDestinations(menu,c,false);
        AddMenu(menu,"快速排序二级分类",()=>SortCategories(c.ParentId));
    }
    void AddCategoryDestinations(ItemsControl parent,Category c,bool copying)
    {
        var menu=new MenuItem { Header=copying?"复制到":"移动到" };
        if(c.ParentId!=null)
        {
            foreach(var dest in store.Data.Categories.Where(x=>x.ParentId==null&&x.Id!=c.ParentId))
                AddMenu(menu,store.CategoryName(dest.Id),()=>{
                    if(copying)store.CopyCategory(c.Id,dest.Id);else store.MoveCategory(c.Id,dest.Id);RefreshCategories();Refresh();
                });
        }
        else
        {
            var scopes=new List<(string? Id,string Label)> { (null,"本机话术") };
            scopes.AddRange(store.Data.Groups.Select(x=>((string?)x.Id,x.Name)));
            foreach(var scope in scopes.Where(x=>x.Id!=c.GroupId))
                AddMenu(menu,scope.Label,()=>{
                    if(copying)store.CopyCategoryToGroup(c.Id,scope.Id);else store.MoveCategoryToGroup(c.Id,scope.Id);
                    RefreshCategories("all");Refresh();
                });
        }
        menu.IsEnabled=menu.Items.Count>0;parent.Items.Add(menu);
    }
    void ChangeCategoryColor(Category cat)
    {
        using var chooser=new System.Windows.Forms.ColorDialog { FullOpen=true };
        if(chooser.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
        var color=chooser.Color;
        store.Change(d=>d.Categories.First(x=>x.Id==cat.Id).BackgroundColor=$"#{color.R:X2}{color.G:X2}{color.B:X2}");
        RefreshCategories();Refresh();
    }
    void ChangeCategoryRailHeight()
    {
        var value=InputValue("一级分类区域高度","输入 90–700 的像素高度。",store.Data.Settings.CategoryRailHeight.ToString(CultureInfo.InvariantCulture));
        if(value==null)return;
        if(!double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var height)||!double.IsFinite(height)||height<90||height>700)
            throw new InvalidOperationException("请输入 90–700 之间的数字。");
        store.Change(d=>d.Settings.CategoryRailHeight=height);UpdateDensity();
    }
    void ExportCategory(string id)
    {
        var entries=store.EntriesInCategory(id).Where(e=>e.PlainText.Length>0).ToList();
        var save=new Microsoft.Win32.SaveFileDialog { Filter="CSV 文字表格 (*.csv)|*.csv",FileName="分类话术.csv" };
        if(save.ShowDialog(this)!=true)return;
        string Quote(string s){if(s.Length>0&&"=+-@\t\r".Contains(s[0]))s="'"+s;return "\""+s.Replace("\"","\"\"")+"\"";}
        var lines=new List<string>{"标题,正文,分类,标签"};
        lines.AddRange(entries.Select(e=>string.Join(",",new[]{e.Title,e.PlainText,store.CategoryName(e.CategoryId),e.Tags}.Select(Quote))));
        File.WriteAllLines(save.FileName,lines,new System.Text.UTF8Encoding(true));Status("已导出该分类的文字话术。");
    }
    void MainMenu_Click(object sender,RoutedEventArgs e)
    {
        var menu=BuildMainMenu();
        menu.PlacementTarget=(Button)sender; menu.Placement=PlacementMode.Top;
        menu.IsOpen=true;
    }
    internal ContextMenu BuildMainMenu()
    {
        var menu=ThemedMenu();
        var theme=new MenuItem { Header="主题风格" };
        void ThemeChoice(string name, string id)
        {
            var choice = new MenuItem { Header=name, IsChecked=Preferences.NormalizeTheme(store.Data.Settings.Theme)==id };
            choice.Click += (_,_) => Guard(() => SetTheme(id));
            theme.Items.Add(choice);
        }
        ThemeChoice("清新绿",Preferences.GreenTheme);
        ThemeChoice("玻璃黏土",Preferences.ClayGlassTheme);
        menu.Items.Add(theme);
        AddMenu(menu,"快捷键",()=>OpenSettings("快捷键"));
        menu.Items.Add(new Separator());
        var import=new MenuItem { Header="导入" };AddMenu(import,"导入文字表格",ImportTextTable);AddMenu(import,"恢复完整备份",Restore); menu.Items.Add(import);
        var export=new MenuItem { Header="导出" };AddMenu(export,"导出文字表格",ExportCsv);AddMenu(export,"完整备份",Backup);menu.Items.Add(export);
        AddMenu(menu,"管理分类",()=>{new CategoryDialog(store){Owner=this}.ShowDialog();RefreshCategories();Refresh();});
        AddMenu(menu,"回收站",()=>CategoryFilter.SelectedValue="trash");
        return menu;
    }
    void SetTheme(string theme)
    {
        StopHover(); CloseHistory();
        store.Change(d=>d.Settings.Theme=theme);ThemeResources.ApplyMain(this,theme);SyncContentTabs();SyncCategoryRail();
    }
}
