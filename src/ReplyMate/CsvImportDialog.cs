using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace ReplyMate;
public sealed class CsvImportDialog : AppDialog
{
    readonly IReadOnlyList<List<string>> rows;
    readonly IReadOnlyList<int>? rowNumbers;
    readonly LibraryStore store;
    readonly string? groupId;
    readonly ComboBox[] selectors = new ComboBox[5];
    readonly CheckBox split = new() { Content = "将分类文字中的「 / 」拆为两级（旧版表格可选）", Margin = new Thickness(4,8,4,8) };
    readonly TextBlock summary = new() { Margin = new Thickness(4,8,4,8), TextWrapping = TextWrapping.Wrap };
    readonly TextBox detail = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly DataGrid table = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column, EnableRowVirtualization = true, MinHeight = 120 };
    readonly Button confirm;
    bool ready;
    readonly bool template;
    public ImportPreview? Result { get; private set; }
    record ColumnChoice(int Index, string Name);
    public CsvImportDialog(string csv, LibraryStore store, string? groupId = null, bool requireTemplate = false)
        : this(CsvTransfer.Parse(csv.TrimStart('\uFEFF')), store, groupId: groupId, requireTemplate: requireTemplate) { }

    internal CsvImportDialog(XlsxTextSheet sheet, LibraryStore store, string? groupId = null, bool requireTemplate = false)
        : this(sheet.Rows, store, sheet.RowNumbers, sheet.Name, groupId, requireTemplate) { }

    CsvImportDialog(IReadOnlyList<List<string>> rows, LibraryStore store, IReadOnlyList<int>? rowNumbers = null, string? sheetName = null, string? groupId = null, bool requireTemplate = false)
        : base(store.Data.Settings.Theme)
    {
        this.rows = rows; this.store = store; this.rowNumbers = rowNumbers; this.groupId = groupId;
        if (rows.Count == 0) throw new System.IO.InvalidDataException("表格为空。");
        template = CsvTransfer.IsTemplate(rows[0]);
        if(requireTemplate && !template)
            throw new System.IO.InvalidDataException($"第 {rowNumbers?[0] ?? 1} 行第 1–4 列应依次为「标题、正文、一级分类、二级分类」。请下载模板，保留表头后再上传。");
        var detected = CsvTransfer.DetectColumns(rows[0]);
        Title = "导入文字表格 · 预览"; Width = 930; Height = 720; MinWidth = 700; MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel { Margin = new Thickness(16) }; Content = panel;
        var top = new StackPanel(); DockPanel.SetDock(top,Dock.Top); panel.Children.Add(top);
        var source = sheetName == null ? "" : $"Excel 工作表「{sheetName}」，第 {rowNumbers![0]} 行作为列名。\n";
        var groupName = store.Data.Groups.FirstOrDefault(g => g.Id == groupId)?.Name ?? (groupId == null ? "默认" : "分组已不存在");
        top.Children.Add(Ui.Label(source + $"导入到分组「{groupName}」。\n" + "先选择表格各列的用途，再核对下方内容。此时尚未写入资料库。"));
        var mapping = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5 };
        string[] labels = { "标题（可选）","正文（必选）","分类 / 一级分类","标签（可选）","二级分类（可选）" };
        int[] values = { detected.Title,detected.Body,detected.Category,detected.Tags,detected.Subcategory };
        var choices = new[] { new ColumnChoice(-1,"不使用") }.Concat(rows[0].Select((h,i) => new ColumnChoice(i,$"第{i+1}列 · {(string.IsNullOrWhiteSpace(h) ? "未命名" : h)}"))).ToList();
        for (int i = 0; i < selectors.Length; i++)
        {
            var cell = new StackPanel { Margin = new Thickness(2) }; cell.Children.Add(Ui.Label(labels[i]));
            var combo = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Name", SelectedValuePath = "Index", SelectedValue = values[i], MinWidth = 115 };
            AutomationProperties.SetName(combo,labels[i]); selectors[i] = combo;
            combo.SelectionChanged += (_,_) => UpdatePreview(); cell.Children.Add(combo); mapping.Children.Add(cell);
        }
        if(template)
            top.Children.Add(Ui.Label("已识别话术模板：标题、正文、一级分类必填；二级分类可留空。"));
        else { top.Children.Add(mapping); top.Children.Add(split); }
        split.Checked += (_,_) => UpdatePreview(); split.Unchecked += (_,_) => UpdatePreview();
        top.Children.Add(Ui.Label("完全重复（标题、正文、分类和标签均相同）及空正文会跳过；取消不会改动资料。点选一行可查看完整正文。"));
        var bottom = new StackPanel(); DockPanel.SetDock(bottom,Dock.Bottom); panel.Children.Add(bottom);
        bottom.Children.Add(summary); bottom.Children.Add(Ui.Label("选中行的完整正文")); bottom.Children.Add(detail);
        AutomationProperties.SetName(detail,"预览完整正文"); AutomationProperties.SetName(table,"导入逐行预览");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,10,0,0) };
        buttons.Children.Add(Ui.Button("取消",() => DialogResult = false));
        confirm = Ui.Button("确认导入",() => { if (Result?.Rows.Count > 0) DialogResult = true; },true);
        buttons.Children.Add(confirm); bottom.Children.Add(buttons);
        void Column(string header,string path,double width) => table.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = new DataGridLength(width) });
        Column("记录行",nameof(ImportLine.RowNumber),60); Column("处理结果",nameof(ImportLine.Status),145); Column("标题",nameof(ImportLine.Title),155);
        Column("正文",nameof(ImportLine.Body),220); Column("最终分类",nameof(ImportLine.Category),170); Column("标签",nameof(ImportLine.Tags),100);
        table.SelectionChanged += (_,_) => detail.Text = (table.SelectedItem as ImportLine)?.Body ?? "";
        panel.Children.Add(table); ready = true; UpdatePreview();
    }
    void UpdatePreview()
    {
        if (!ready) return;
        Result = null; confirm.IsEnabled = false; table.ItemsSource = null; detail.Text = "";
        try
        {
            int Selected(int i) => selectors[i].SelectedValue is int index ? index : -1;
            var map = new CsvColumns(Selected(0),Selected(1),Selected(2),Selected(3),Selected(4),split.IsChecked == true);
            if(template) CsvTransfer.ValidateTemplateRows(rows,rowNumbers);
            var preview = CsvTransfer.PreviewRows(rows,store,map,rowNumbers,groupId);
            Result = preview; table.ItemsSource = preview.Lines;
            summary.Text = $"将导入 {preview.Rows.Count} 条；跳过：完全重复 {preview.Duplicates} 条，空正文 {preview.Empty} 条，分类问题 {preview.Invalid} 条。确认后会先备份现有资料。";
            confirm.Content = $"确认导入 {preview.Rows.Count} 条"; confirm.IsEnabled = preview.Rows.Count > 0;
            if (table.Items.Count > 0) table.SelectedIndex = 0;
        }
        catch (Exception ex) { summary.Text = ex.Message; confirm.Content = "确认导入"; }
    }
}
