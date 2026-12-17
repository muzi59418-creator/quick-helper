using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ReplyMate;

public partial class MainWindow
{
    readonly bool enableLocalQaMenu;

    internal void ToggleSubcategory(SpeechGroupHeader header)
    {
        if (!expandedGroups.Add(header.Category.Id)) expandedGroups.Remove(header.Category.Id);
        Refresh();
    }

    void RevealSpeechEntry(Entry entry)
    {
        var category = store.Data.Categories.First(c => c.Id == entry.CategoryId);
        groupScope = category.GroupId;
        if (category.ParentId != null) expandedGroups.Add(category.Id);
        RefreshCategories(category.ParentId ?? category.Id);
        Refresh(entry.Id);
    }

    void StyleSpeechTab(Button tab, bool active)
    {
        if (active) tab.SetResourceReference(Control.BackgroundProperty, "SelectedTabPaper");
        else tab.Background = Brushes.Transparent;
        if (active) tab.SetResourceReference(Control.ForegroundProperty, "SelectedTabInk");
        else tab.ClearValue(Control.ForegroundProperty);
        tab.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        AutomationProperties.SetItemStatus(tab, active ? "当前分组" : "");
    }

    void ConfigureScopeControl()
    {
        var current = store.Data.Groups.FirstOrDefault(g => g.Id == groupScope);
        if (current == null) groupScope = null;
        ManageButton.ToolTip = $"当前：{current?.Name ?? "本机话术"} · 切换分组与管理分类";
        SyncContentTabs();
        GroupRail.Children.Clear();
        foreach (var group in store.Data.Groups)
        {
            var tab = new Button {
                Style = (Style)FindResource("FlatButton"), Tag = group.Id, ToolTip = group.Name,
                FontSize = 14, Margin = new Thickness(1,4,1,4), Padding = new Thickness(6,1,6,1),
                Content = new TextBlock { Text = group.Name, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            AutomationProperties.SetName(tab, "分组：" + group.Name);
            StyleSpeechTab(tab, current?.Id == group.Id);
            tab.Click += (_,_) => Guard(() => SwitchSpeechGroup(group.Id));
            GroupRail.Children.Add(tab);
        }
        FitSpeechTabs();
    }

    void GroupRail_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitSpeechTabs();
    }

    // Keep the active tab in view and retain the order of all visible groups.
    // The adjacent chevron always offers the complete list, including long names.
    void FitSpeechTabs()
    {
        double remaining = Math.Floor(GroupRail.ActualWidth);
        double cap = Math.Min(114, remaining >= 98 && GroupRail.Children.Count > 1 ? Math.Floor(remaining / 2) : remaining);
        foreach (var tab in GroupRail.Children.OfType<Button>().OrderByDescending(t => Equals(t.Tag, groupScope)))
        {
            if (remaining < 36) { tab.Visibility = Visibility.Collapsed; continue; }
            tab.MaxWidth = Math.Min(cap, remaining) - tab.Margin.Left - tab.Margin.Right;
            tab.Visibility = Visibility.Visible;
            tab.Measure(new Size(double.PositiveInfinity, TopToolbar.Height));
            remaining -= Math.Ceiling(tab.DesiredSize.Width);
        }
    }

    string FirstRootCategoryId() => CurrentScopeCategories().FirstOrDefault(c => c.ParentId == null)?.Id ?? "all";

    void SwitchSpeechGroup(string? id)
    {
        if (id != null && !store.Data.Groups.Any(g => g.Id == id)) return;
        groupScope = id;
        SearchBox.Clear();
        RefreshCategories(FirstRootCategoryId());
        Refresh();
    }

    void AddGroup_Click(object sender, RoutedEventArgs e) => Guard(AskForSpeechGroup);
    void AskForSpeechGroup()
    {
        var name = InputValue("新增分组", "分组名称", "");
        if (name != null) CreateSpeechGroup(name);
    }

    internal void CreateSpeechGroup(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("请填写分组名称。");
        if (name.Any(char.IsControl) || new StringInfo(name).LengthInTextElements > 24)
            throw new InvalidOperationException("请填写不超过 24 个字的单行名称。");
        if (name is "话术" or "本机话术" || store.Data.Groups.Any(g => name.Equals(g.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("已存在同名分组，请换一个名称。");
        var group = new SpeechGroup { Name = name };
        store.Change(d => d.Groups.Add(group));
        SwitchSpeechGroup(group.Id);
    }

    internal void AddGroupChoices(ContextMenu menu)
    {
        var choices = new MenuItem { Header="切换分组" };
        void Choice(string? id, string name)
        {
            var item = new MenuItem { Header=name, IsChecked=id == groupScope };
            item.Click += (_, _) => Guard(() => SwitchSpeechGroup(id));
            choices.Items.Add(item);
        }
        Choice(null, "本机话术");
        foreach (var group in store.Data.Groups) Choice(group.Id, group.Name);
        choices.Items.Add(new Separator());
        AddMenu(choices, "新增分组", AskForSpeechGroup);
        if (store.Data.Groups.FirstOrDefault(g=>g.Id==groupScope) is SpeechGroup active)
        {
            AddMenu(choices,"删除当前分组",()=>{
                if(!ThemedPrompt.Confirm(this,$"删除分组「{active.Name}」？组内分类和话术会移回本机话术，不删除内容。","删除分组","确认删除"))return;
                store.DeleteGroupKeepingEntries(active.Id);
                SwitchSpeechGroup(null);
            });
        }
        menu.Items.Add(choices);
    }

    void ManageScopeCategories()
    {
        modal = true;
        try
        {
            new CategoryDialog(store, groupScope) { Owner = this }.ShowDialog();
            RefreshCategories();
            Refresh();
        }
        finally { modal = false; }
    }

    internal ContextMenu BuildSpeechMenu()
    {
        var menu = ThemedMenu();
        AddGroupChoices(menu);
        AddMenu(menu, "管理分类", ManageScopeCategories);
        if (store.Data.Entries.FirstOrDefault(x => x.Id == lastDeleted && x.DeletedAt != null) is Entry deleted)
            AddMenu(menu, "撤销最近一次删除", () => {
                store.RestoreEntry(deleted.Id);
                ShowSavedEntry(deleted.Id);
                Status("已恢复。");
            });
        menu.Items.Add(new Separator());
        var tools = new MenuItem { Header = "资料与备份" };
        AddMenu(tools, "导入文字表格（Excel / CSV）", ImportTextTable);
        AddMenu(tools, "导出文字表格（CSV）", ExportCsv);
        AddMenu(tools, "完整备份（包含附件）", Backup);
        AddMenu(tools, "从完整备份恢复", Restore);
        AddMenu(tools, "打开资料保存位置", () => Process.Start(new ProcessStartInfo(store.Root) { UseShellExecute = true }));
        if (!AppEdition.WeChatOnly && (enableLocalQaMenu || store.Data.Settings.DirectSend))
            AddMenu(tools, "打开本地测试会话", () => {
                var fixture = new TestChatWindow();
                fixture.Show();
                Bind(new TargetWindow(new System.Windows.Interop.WindowInteropHelper(fixture).Handle, Environment.ProcessId, "ReplyMate", fixture.Title, "本地测试窗口"));
            });
        menu.Items.Add(tools);
        return menu;
    }
}
