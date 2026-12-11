using System.IO.Compression;
using System.Text;

// Existing desktop fixture, retained so both environments read the same samples.
internal static class WorkbookFixture
{
    internal static void WriteXlsxFixture(string path, string sheetTarget = "worksheets/list.xml", string targetMode = "Internal")
    {
        const string spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string package = "http://schemas.openxmlformats.org/package/2006/relationships";
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string location, string contents)
        {
            using var writer = new StreamWriter(archive.CreateEntry(location).Open(), new UTF8Encoding(false));
            writer.Write(contents);
        }
        Add("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/hidden.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/list.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>
            </Types>
            """);
        Add("_rels/.rels", $$"""
            <Relationships xmlns="{{package}}"><Relationship Id="document" Type="{{relations}}/officeDocument" Target="xl/workbook.xml"/></Relationships>
            """);
        Add("xl/workbook.xml", $$"""
            <workbook xmlns="{{spreadsheet}}" xmlns:r="{{relations}}"><sheets>
              <sheet name="内部模板" state="hidden" sheetId="1" r:id="hidden"/>
              <sheet name="话术整理" state="visible" sheetId="2" r:id="visible"/>
            </sheets></workbook>
            """);
        Add("xl/_rels/workbook.xml.rels", $$"""
            <Relationships xmlns="{{package}}">
              <Relationship Id="hidden" Type="{{relations}}/worksheet" Target="worksheets/hidden.xml"/>
              <Relationship Id="visible" Type="{{relations}}/worksheet" Target="{{sheetTarget}}" TargetMode="{{targetMode}}"/>
              <Relationship Id="strings" Type="{{relations}}/sharedStrings" Target="sharedStrings.xml"/>
            </Relationships>
            """);
        Add("xl/worksheets/hidden.xml", $$"""
            <worksheet xmlns="{{spreadsheet}}"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>仅隐藏表可见</t></is></c></row></sheetData></worksheet>
            """);
        Add("xl/sharedStrings.xml", $$"""
            <sst xmlns="{{spreadsheet}}">
              <si><t>标题</t></si>
              <si><r><t xml:space="preserve">  第一行🙂</t></r><r><t xml:space="preserve">_x000A_第二行  </t></r><rPh sb="0" eb="2"><t>ignored phonetics</t></rPh></si>
              <si><t>Excel分类</t></si>
            </sst>
            """);
        Add("xl/worksheets/list.xml", $$"""
            <worksheet xmlns="{{spreadsheet}}"><sheetData>
              <row r="1"><c r="A1"/></row>
              <row r="2"><c r="A2" t="s"><v>0</v></c><c r="C2" t="inlineStr"><is><t>正文</t></is></c><c r="D2" t="inlineStr"><is><t>分类</t></is></c><c r="E2" t="inlineStr"><is><t>标签</t></is></c><c r="XFD2"/></row>
              <row r="3"><c r="A3" t="inlineStr"><is><t>Excel多行</t></is></c><c r="C3" t="s"><v>1</v></c><c t="s"><v>2</v></c><c r="E3" t="inlineStr"><is><r><t>标签</t></r><r><t>🙂</t></r></is></c></row>
              <row r="5"><c r="A5" t="inlineStr"><is><t>有缓存公式</t></is></c><c r="C5" t="str"><f>HYPERLINK("https://example.invalid","缓存文字")</f><v>缓存文字_x005F_x000D_</v></c></row>
              <row r="7"><c r="A7" t="inlineStr"><is><t>公式未缓存</t></is></c><c r="C7" t="str"><f>"未缓存结果"</f></c></row>
              <row r="9"><c r="A9" t="inlineStr"><is><t>Excel多行</t></is></c><c r="C9" t="s"><v>1</v></c><c r="D9" t="s"><v>2</v></c><c r="E9" t="inlineStr"><is><t>标签🙂</t></is></c></row>
              <row><c r="A12" t="inlineStr"><is><t>未命名列</t></is></c><c r="F12" t="inlineStr"><is><t>可手动映射</t></is></c></row>
            </sheetData></worksheet>
            """);
    }
}
