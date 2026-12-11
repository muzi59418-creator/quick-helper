using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ReplyMate;

internal sealed record XlsxTextSheet(string Name, List<List<string>> Rows, List<int> RowNumbers);

internal static class XlsxTextTransfer
{
    const string PackageRelations = "http://schemas.openxmlformats.org/package/2006/relationships";
    const string OfficeRelations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    const string StrictOfficeRelations = "http://purl.oclc.org/ooxml/officeDocument/relationships";
    const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string StrictSpreadsheet = "http://purl.oclc.org/ooxml/spreadsheetml/main";
    const long MiB = 1024 * 1024;
    const int MaximumRows = 50_000;
    const int MaximumColumns = 1_024;

    sealed record Relationship(string Type, string Target, bool IsExternal)
    {
        public bool Is(string kind) => Type == OfficeRelations + "/" + kind || Type == StrictOfficeRelations + "/" + kind;
    }

    public static XlsxTextSheet ReadFirstVisibleSheet(string path)
    {
        if (new FileInfo(path).Length > 64 * MiB) throw new InvalidDataException("Excel 文件过大，请拆分后再导入。");
        using var zip = OpenWorkbook(path);
        if (zip.Entries.Count > 10_000 || zip.Entries.Sum(e => e.Length) > 128 * MiB)
            throw new InvalidDataException("Excel 文件展开后过大，请拆分后再导入。");

        var parts = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
            if (!entry.FullName.EndsWith('/') && !parts.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("Excel 文件含有重名部件。");

        var package = ReadRelationships(parts, "_rels/.rels");
        var office = FindRelationship(package, "officeDocument") ?? throw new InvalidDataException("Excel 文件缺少工作簿。");
        var workbookPath = ResolveTarget("", office);
        var workbook = ReadXml(parts, workbookPath, 2 * MiB);
        var ns = GetSpreadsheetNamespace(workbook, "workbook");
        int slash = workbookPath.LastIndexOf('/') + 1;
        var relationships = ReadRelationships(parts, workbookPath[..slash] + "_rels/" + workbookPath[slash..] + ".rels");

        var sheets = workbook.Element(ns + "sheets")?.Elements(ns + "sheet") ?? Enumerable.Empty<XElement>();
        foreach (var sheet in sheets.Where(s => ((string?)s.Attribute("state")) is null or "visible"))
        {
            var id = (string?)sheet.Attribute(XName.Get("id", OfficeRelations)) ?? (string?)sheet.Attribute(XName.Get("id", StrictOfficeRelations));
            if (id == null || !relationships.TryGetValue(id, out var item)) throw new InvalidDataException("Excel 无法定位可见工作表。");
            if (!item.Is("worksheet")) continue; // e.g. a visible chart sheet before the first actual table

            var sharedText = FindRelationship(relationships, "sharedStrings");
            var sharedStrings = sharedText == null ? Array.Empty<string>() : ReadSharedStrings(parts, ResolveTarget(workbookPath, sharedText));
            var worksheet = ReadXml(parts, ResolveTarget(workbookPath, item), 24 * MiB);
            return ReadSheet(worksheet, (string?)sheet.Attribute("name") ?? "工作表", sharedStrings);
        }

        throw new InvalidDataException("Excel 文件没有可见的文字工作表。");
    }

    static Dictionary<string, Relationship> ReadRelationships(Dictionary<string, ZipArchiveEntry> parts, string path)
    {
        var root = ReadXml(parts, path, 2 * MiB);
        XNamespace ns = PackageRelations;
        if (root.Name != ns + "Relationships") throw new InvalidDataException("Excel 文件的部件关系格式无效。");
        var result = new Dictionary<string, Relationship>(StringComparer.Ordinal);
        foreach (var element in root.Elements(ns + "Relationship"))
        {
            var id = (string?)element.Attribute("Id");
            var type = (string?)element.Attribute("Type");
            var target = (string?)element.Attribute("Target");
            bool external = string.Equals((string?)element.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(type) || string.IsNullOrEmpty(target) ||
                !result.TryAdd(id, new Relationship(type, target, external)))
                throw new InvalidDataException("Excel 文件的部件关系不完整或重名。");
        }
        return result;
    }

    static Relationship? FindRelationship(Dictionary<string, Relationship> relationships, string kind)
    {
        var matches = relationships.Values.Where(v => v.Is(kind)).Take(2).ToList();
        if (matches.Count > 1) throw new InvalidDataException("Excel 文件含有重复的工作簿或共享文字部件。");
        return matches.FirstOrDefault();
    }

    static string ResolveTarget(string source, Relationship relationship)
    {
        var target = relationship.Target;
        if (relationship.IsExternal || target.StartsWith("//", StringComparison.Ordinal) || target.IndexOfAny(['\\', ':', '?', '#']) >= 0)
            throw new InvalidDataException("Excel 包含外部或无效的工作表路径。");

        var folder = source[..(source.LastIndexOf('/') + 1)];
        var segments = target.StartsWith('/') ? new List<string>() : folder.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var segment in target.TrimStart('/').Split('/'))
        {
            var decoded = Uri.UnescapeDataString(segment);
            if (decoded.Length == 0 || decoded.IndexOfAny(['/', '\\', ':', '?', '#', '\0']) >= 0)
                throw new InvalidDataException("Excel 部件路径无效。");
            if (decoded == ".") continue;
            if (decoded == "..")
            {
                if (segments.Count == 0) throw new InvalidDataException("Excel 部件路径超出文件范围。");
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(segment);
        }
        return string.Join('/', segments);
    }

    static ZipArchive OpenWorkbook(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException ex) { throw new InvalidDataException("无法打开这个 .xlsx 工作簿，请检查文件格式或在 Excel 中重新保存。", ex); }
    }

    static XElement ReadXml(Dictionary<string, ZipArchiveEntry> parts, string path, long limit)
    {
        if (!parts.TryGetValue(path, out var entry)) throw new InvalidDataException("Excel 文件缺少所需的表格部件。");
        if (entry.Length > limit) throw new InvalidDataException("Excel 表格部件过大，请拆分后再导入。");
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit });
        try { return XDocument.Load(xml, LoadOptions.PreserveWhitespace).Root ?? throw new InvalidDataException("Excel 表格部件为空。"); }
        catch (XmlException ex) { throw new InvalidDataException("Excel 工作簿内容无效或过大，请在 Excel 中检查并重新保存。", ex); }
    }

    static XNamespace GetSpreadsheetNamespace(XElement root, string expectedName)
    {
        if (root.Name.LocalName != expectedName || root.Name.NamespaceName is not (Spreadsheet or StrictSpreadsheet))
            throw new InvalidDataException("Excel 表格格式无法识别。");
        return root.Name.Namespace;
    }

    static string[] ReadSharedStrings(Dictionary<string, ZipArchiveEntry> parts, string path)
    {
        var root = ReadXml(parts, path, 24 * MiB);
        var ns = GetSpreadsheetNamespace(root, "sst");
        return root.Elements(ns + "si").Select(element => ReadRichText(element, ns)).ToArray();
    }

    static string ReadRichText(XElement element, XNamespace ns) => string.Concat(element.Elements()
        .SelectMany(child => child.Name == ns + "t" ? new[] { child } : child.Name == ns + "r" ? child.Elements(ns + "t") : Enumerable.Empty<XElement>())
        .Select(text => DecodeText(text.Value)));

    static string DecodeText(string text) => Regex.Replace(text, "_x([0-9a-fA-F]{4})_", match =>
        ((char)int.Parse(match.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

    static XlsxTextSheet ReadSheet(XElement worksheet, string name, string[] sharedStrings)
    {
        var ns = GetSpreadsheetNamespace(worksheet, "worksheet");
        var rows = new List<List<string>>();
        var rowNumbers = new List<int>();
        int previousRow = 0, totalCells = 0, widest = 0;
        long totalCharacters = 0;
        var dataRows = worksheet.Element(ns + "sheetData")?.Elements(ns + "row") ?? Enumerable.Empty<XElement>();
        foreach (var dataRow in dataRows)
        {
            var cells = dataRow.Elements(ns + "c");
            var rowAttribute = (string?)dataRow.Attribute("r");
            var firstAddress = cells.Select(c => (string?)c.Attribute("r")).FirstOrDefault(a => a != null);
            int rowNumber = rowAttribute != null ? ParseRowNumber(rowAttribute) : firstAddress != null ? ParseAddress(firstAddress).Row : previousRow + 1;
            if (rowNumber <= previousRow || rowNumber > 1_048_576) throw new InvalidDataException("Excel 行号无效或重复。");
            previousRow = rowNumber;

            var row = new List<string>();
            int nextColumn = 0;
            foreach (var cell in cells)
            {
                var reference = (string?)cell.Attribute("r");
                var address = reference == null ? (Column: nextColumn, Row: rowNumber) : ParseAddress(reference);
                if (address.Row != rowNumber || address.Column < nextColumn || address.Column >= 16_384)
                    throw new InvalidDataException("Excel 单元格位置无效或重复。");
                nextColumn = address.Column + 1;

                var content = ReadCell(cell, ns, sharedStrings);
                if (content.Length == 0) continue; // a formatted empty cell need not extend the table
                if (address.Column >= MaximumColumns) throw new InvalidDataException("Excel 列数过多，请仅保留要导入的列。");
                while (row.Count < address.Column) row.Add("");
                row.Add(content);
                totalCharacters += content.Length;
            }

            if (row.Count == 0 && (rows.Count == 0 || nextColumn == 0)) continue;
            if (rows.Count >= MaximumRows || (totalCells += row.Count) > 2_000_000 || totalCharacters > 32 * MiB)
                throw new InvalidDataException("Excel 表格内容过多，请拆分后再导入。");
            widest = Math.Max(widest, row.Count);
            rows.Add(row);
            rowNumbers.Add(rowNumber);
        }

        if (rows.Count == 0) throw new InvalidDataException("Excel 工作表没有可导入的内容。");
        while (rows[0].Count < widest) rows[0].Add("");
        return new XlsxTextSheet(name, rows, rowNumbers);
    }

    static int ParseRowNumber(ReadOnlySpan<char> value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row is < 1 or > 1_048_576)
            throw new InvalidDataException("Excel 行号无效。");
        return row;
    }

    static (int Column, int Row) ParseAddress(string address)
    {
        int length = 0, column = 0;
        while (length < address.Length && address[length] is >= 'A' and <= 'Z')
        {
            column = column * 26 + address[length++] - 'A' + 1;
            if (column > 16_384) throw new InvalidDataException("Excel 单元格列号无效。");
        }
        if (column == 0) throw new InvalidDataException("Excel 单元格位置无效。");
        return (column - 1, ParseRowNumber(address.AsSpan(length)));
    }

    static string ReadCell(XElement cell, XNamespace ns, string[] sharedStrings)
    {
        var cached = (string?)cell.Element(ns + "v");
        var type = (string?)cell.Attribute("t");
        bool formula = cell.Element(ns + "f") != null;
        if (formula && cached == null) return "";
        if (!formula && type == "inlineStr" && cell.Element(ns + "is") is XElement inline) return ReadRichText(inline, ns);
        if (cached == null || type == "e") return "";
        if (type == "s")
        {
            if (!int.TryParse(cached, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index < 0 || index >= sharedStrings.Length)
                throw new InvalidDataException("Excel 的共享文字编号无效。");
            return sharedStrings[index];
        }
        return type == "b" ? (cached == "1" ? "TRUE" : "FALSE") : DecodeText(cached);
    }
}
