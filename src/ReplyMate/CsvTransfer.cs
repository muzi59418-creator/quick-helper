using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ReplyMate;
public record ImportRow(string Title, string Body, string Category, string Tags, string Subcategory = "")
{
    public string CategoryPath => Subcategory.Length == 0 ? Category : Category + " / " + Subcategory;
}
public record ImportLine(int RowNumber, string Status, string Title, string Body, string Category, string Tags);
public record ImportPreview(List<ImportRow> Rows, int Duplicates, int Empty)
{
    public List<ImportLine> Lines { get; init; } = new();
    public int Invalid { get; init; }
    public string? GroupId { get; init; }
}
public record CsvColumns(int Title, int Body, int Category, int Tags, int Subcategory = -1, bool SplitCategoryPath = false);
public static class CsvTransfer
{
    internal const string Template = "标题,正文,一级分类,二级分类\r\n";
    internal static bool IsTemplate(IReadOnlyList<string> header) =>
        header.SequenceEqual(new[] { "标题","正文","一级分类","二级分类" },StringComparer.Ordinal);

    internal static void ValidateTemplateRows(IReadOnlyList<List<string>> rows,IReadOnlyList<int>? rowNumbers)
    {
        var errors = new List<string>();
        for(int i=1;i<rows.Count;i++)
        {
            var cells=rows[i];
            if(cells.All(string.IsNullOrWhiteSpace)) continue;
            var row = rowNumbers?[i] ?? i+1;
            if(cells.Count>4 && cells.Skip(4).Any(c=>!string.IsNullOrWhiteSpace(c)))
                errors.Add($"第 {row} 行第 5 列起：模板只有四列。");
            for(int column=0;column<3;column++)
                if(column>=cells.Count || string.IsNullOrWhiteSpace(cells[column]))
                    errors.Add($"第 {row} 行第 {column+1} 列（{rows[0][column]}）：必填。");
        }
        if(errors.Count>0) throw new InvalidDataException(string.Join("；",errors.Take(8)) +
            (errors.Count>8 ? $"（共 {errors.Count} 个问题）" : ""));
    }

    public static List<List<string>> Parse(string csv)
    {
        var rows = new List<List<string>>(); var row = new List<string>(); var cell = new StringBuilder(); bool quoted = false;
        for (int i = 0; i < csv.Length; i++)
        {
            char c = csv[i];
            if (c == '"') { if (quoted && i+1 < csv.Length && csv[i+1] == '"') { cell.Append('"'); i++; } else quoted = !quoted; }
            else if (c == ',' && !quoted) { row.Add(cell.ToString()); cell.Clear(); }
            else if ((c == '\r' || c == '\n') && !quoted) { if (c == '\r' && i+1 < csv.Length && csv[i+1] == '\n') i++; row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = new(); }
            else cell.Append(c);
        }
        if (quoted) throw new InvalidDataException("表格引号未闭合，请检查 CSV 文件。");
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }
    public static CsvColumns DetectColumns(List<string> headers)
    {
        int Col(params string[] names) => headers.FindIndex(h => names.Any(n => h.Trim().Equals(n,StringComparison.OrdinalIgnoreCase)));
        int root = Col("一级分类","root_category"), child = Col("二级分类","subcategory");
        return new(Col("标题","title"),Col("正文","内容","body","content"),root >= 0 ? root : Col("分类","category"),Col("标签","tags"),child);
    }
    public static ImportPreview Preview(string csv, LibraryStore store, CsvColumns? columns = null, string? groupId = null) =>
        PreviewRows(Parse(csv.TrimStart('\uFEFF')), store, columns, groupId: groupId);

    internal static ImportPreview PreviewRows(IReadOnlyList<List<string>> rows, LibraryStore store, CsvColumns? columns = null,
        IReadOnlyList<int>? rowNumbers = null, string? groupId = null)
    {
        RequireGroup(store.Data, groupId);
        if (rows.Count == 0) throw new InvalidDataException("表格为空。");
        var map = columns ?? DetectColumns(rows[0]);
        var indexes = new[] { map.Title,map.Body,map.Category,map.Tags,map.Subcategory };
        if (map.Body < 0) throw new InvalidDataException("请选择哪一列作为正文。");
        if (indexes.Any(i => i < -1 || i >= rows[0].Count)) throw new InvalidDataException("选择的列不在表格中。");
        if (indexes.Where(i => i >= 0).Distinct().Count() != indexes.Count(i => i >= 0)) throw new InvalidDataException("同一列不能同时用于两个字段，请重新选择。");
        if (map.Subcategory >= 0 && map.Category < 0) throw new InvalidDataException("选择二级分类时，也需要选择一级分类列。");
        if (map.SplitCategoryPath && map.Subcategory >= 0) throw new InvalidDataException("已选择二级分类列，无需再拆分分类文字。");
        var result = new List<ImportRow>(); var lines = new List<ImportLine>(); int duplicates = 0, empty = 0, invalid = 0;
        (string,string,string,string,string) Key(string title,string body,string root,string child,string tags) => (title,body,root,child,tags);
        var categories = store.Data.Categories.ToDictionary(c => c.Id);
        var known = new HashSet<(string,string,string,string,string)>();
        foreach (var e in store.Data.Entries.Where(e => e.DeletedAt == null))
        {
            var c = categories[e.CategoryId];
            var root = c.ParentId == null ? c : categories[c.ParentId];
            if (root.GroupId == groupId)
                known.Add(Key(e.Title,e.PlainText,root.Name,c.ParentId == null ? "" : c.Name,e.Tags));
        }
        for (int index = 1; index < rows.Count; index++)
        {
            var row = rows[index]; string Cell(int i) => i >= 0 && i < row.Count ? row[i] : "";
            var content = Cell(map.Body); var heading = Cell(map.Title).Trim(); var root = Cell(map.Category).Trim(); var child = Cell(map.Subcategory).Trim(); var tags = Cell(map.Tags).Trim();
            string status = "将导入";
            if (string.IsNullOrWhiteSpace(content)) { empty++; status = "跳过：正文为空"; }
            else
            {
                if (heading.Length == 0) { var shortText = content.Trim(); heading = shortText[..Math.Min(shortText.Length,32)].Replace("\n"," ").Replace("\r"," "); }
                if (map.SplitCategoryPath && root.Contains(" / "))
                {
                    var parts = root.Split(" / ",StringSplitOptions.None).Select(s => s.Trim()).ToArray();
                    if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace)) status = "跳过：分类需为两级";
                    else { root = parts[0]; child = parts[1]; }
                }
                if (root.Length == 0 && child.Length > 0) status = "跳过：缺少一级分类";
                if (root.Length == 0) root = "导入资料";
                if (status != "将导入") invalid++;
                else if (!known.Add(Key(heading,content,root,child,tags))) { duplicates++; status = "跳过：完全重复"; }
                else result.Add(new ImportRow(heading,content,root,tags,child));
            }
            lines.Add(new ImportLine(rowNumbers?[index] ?? index + 1,status,heading,content,child.Length == 0 ? root : root + " / " + child,tags));
        }
        return new ImportPreview(result,duplicates,empty) { Lines = lines, Invalid = invalid, GroupId = groupId };
    }
    static void RequireGroup(Library library, string? id)
    {
        if (id != null && !library.Groups.Any(group => group.Id == id))
            throw new InvalidDataException("目标分组已不存在，请重新打开导入。");
    }

    public static void Import(ImportPreview preview, LibraryStore store) => store.Change(lib => {
        RequireGroup(lib, preview.GroupId);
        foreach (var row in preview.Rows)
        {
            var cat = lib.Categories.FirstOrDefault(c => c.ParentId == null && c.GroupId == preview.GroupId && c.Name == row.Category);
            if (cat == null) { cat = new Category { Name = row.Category, GroupId = preview.GroupId }; lib.Categories.Add(cat); }
            if (row.Subcategory.Length > 0)
            {
                var child = lib.Categories.FirstOrDefault(c => c.ParentId == cat.Id && c.Name == row.Subcategory);
                if (child == null) { child = new Category { Name = row.Subcategory, ParentId = cat.Id }; lib.Categories.Add(child); }
                cat = child;
            }
            lib.Entries.Add(new Entry { Title = row.Title, CategoryId = cat.Id, Tags = row.Tags, Order = lib.Entries.Count, Parts = new() { new ContentPart { Text = row.Body } } });
        }
    });
    public static string Export(LibraryStore store)
    {
        string Q(string value) { if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value; return "\"" + value.Replace("\"","\"\"") + "\""; }
        var lines = new List<string> { "标题,正文,分类,标签,一级分类,二级分类" };
        foreach (var e in store.Data.Entries.Where(e => e.DeletedAt == null && e.PlainText.Length > 0))
        {
            var c = store.Data.Categories.First(c => c.Id == e.CategoryId);
            var root = c.ParentId == null ? c.Name : store.Data.Categories.First(p => p.Id == c.ParentId).Name;
            lines.Add(string.Join(",",new[] { e.Title,e.PlainText,store.CategoryName(e.CategoryId),e.Tags,root,c.ParentId == null ? "" : c.Name }.Select(Q)));
        }
        return string.Join("\r\n",lines);
    }
}
