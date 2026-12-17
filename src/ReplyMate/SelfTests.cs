using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ReplyMate;
public static class SelfTests
{
    public static int Run(string[] args)
    {
        int index = Array.IndexOf(args,"--report");
        var report = index >= 0 && args.Length > index+1 ? args[index+1] : Path.Combine(Path.GetTempPath(),"replymate-self-test.json");
        var root = Path.Combine(Path.GetTempPath(), "ReplyMateTests", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var results = new List<object>(); int failed = 0;
        void Test(string name, Action action) { try { action(); results.Add(new { name, passed = true, error = "" }); } catch (Exception ex) { failed++; results.Add(new { name, passed = false, error = ex.ToString() }); } }
        void Assert(bool condition, string message = "断言失败") { if (!condition) throw new Exception(message); }
        void Throws(Action action) { bool thrown = false; try { action(); } catch { thrown = true; } Assert(thrown,"预期拒绝操作，但操作成功了"); }
        Test("剪贴板保护：纯图、图文与中断后部分草稿提示不混淆", PreviewClipboardChecks.Notices);
        Test("微信图文草稿按文图文顺序执行，停在失败段且不重试", () => {
            var observed=new List<string>();
            var raster=Enumerable.Repeat(unchecked((int)0xfff5f5f5),120*130).ToArray();
            for(int y=32;y<106;y++) raster[y*120+91]=unchecked((int)0xff07c160);
            Assert(WeChatMixedCaret.HasVisibleCaret(raster,120,130));
            for(int y=32;y<106;y++) for(int x=82;x<91;x++) raster[y*120+x]=unchecked((int)0xff07c160);
            Assert(!WeChatMixedCaret.HasVisibleCaret(raster,120,130));
            Assert(WechatMixedDraft.IsImageDraftCandidate(new Entry { Parts=new(){new(){Kind="image",Asset="sample.png"}} }));
            Assert(!WechatMixedDraft.IsImageDraftCandidate(new Entry { Parts=new(){new(){Kind="file",Asset="sample.pdf"}} }));
            Assert(!WechatMixedDraft.IsImageDraftCandidate(new Entry { Parts=new(){new(){Text="纯文字"}} }));
            int singleWrites=0;
            var soloIssue=WechatMixedDraft.FillOrdered(new WechatMixedDraft.Part[]{new(null,new byte[]{18})},
                ()=>true, part=>{if(part.Png!=null)singleWrites++; return System.Threading.Tasks.Task.FromResult<string?>(null);}).GetAwaiter().GetResult();
            Assert(soloIssue==null && singleWrites==1);
            var order=new WechatMixedDraft.Part[]{new("首行\n次行",null),new(null,new byte[]{18}),new("末行",null)};
            var ok=WechatMixedDraft.FillOrdered(order,()=>true,part=>{
                observed.Add(part.Text ?? "图片"+part.Png![0]);return System.Threading.Tasks.Task.FromResult<string?>(null);
            }).GetAwaiter().GetResult();
            Assert(ok==null && observed.SequenceEqual(new[]{"首行\n次行","图片18","末行"}));
            observed.Clear();
            var issue=WechatMixedDraft.FillOrdered(order,()=>true,part=>{
                observed.Add(part.Text ?? "图片");return System.Threading.Tasks.Task.FromResult<string?>(part.Png!=null ? "焦点变化" : null);
            }).GetAwaiter().GetResult();
            Assert(observed.SequenceEqual(new[]{"首行\n次行","图片"}) && issue?.Contains("第 2 段")==true);
            observed.Clear();
            issue=WechatMixedDraft.FillOrdered(order,()=>observed.Count==0,part=>{
                observed.Add(part.Text!);return System.Threading.Tasks.Task.FromResult<string?>(null);
            }).GetAwaiter().GetResult();
            Assert(observed.Count==1 && issue?.Contains("请核对草稿")==true);
        });
        Test("微信 PDF：只接受单份本地文件，原名副本同名不同内容互不覆盖",()=>PdfDraftChecks.Files(Path.Combine(root,"pdf")));
        Test("微信 PDF：单次 CF_HDROP、复核及取消，未发送不等于填入成功",()=>PdfDraftChecks.Paste(Path.Combine(root,"pdf-paste")));
        Test("个人微信版本只接受 4.2.1.49 和 4.2.1.52；原企微入口不扩大", () => {
            Assert(WeChatAttachmentTrial.ClientVersionAllowed("Weixin","4.2.1.49",false));
            Assert(WeChatAttachmentTrial.ClientVersionAllowed("Weixin","4.2.1.52",false));
            Assert(WeChatAttachmentTrial.ClientVersionAllowed("weixin","4.2.1.52",false));
            Assert(WeChatAttachmentTrial.ClientVersionAllowed("WXWork","5.0.16.6016",true));
            foreach (string? v in new string?[]{null,"","4.2.1.48","4.2.1.50","4.2.1.51","4.2.1.53","4.2.1",
                "4.2.1.052","4.2.1.52 ","4.2.1.52-beta","5.0.16.6016"})
                Assert(!WeChatAttachmentTrial.ClientVersionAllowed("Weixin",v,false),$"意外接受微信版本：{v}");
            Assert(!WeChatAttachmentTrial.ClientVersionAllowed("WeChat","4.2.1.52",false));
            Assert(!WeChatAttachmentTrial.ClientVersionAllowed("Other","4.2.1.52",false));
            Assert(!WeChatAttachmentTrial.ClientVersionAllowed("WXWork","4.2.1.52",false));
            Assert(!WeChatAttachmentTrial.ClientVersionAllowed("WXWork","5.0.16.6016",false));
            Assert(!WeChatAttachmentTrial.ClientVersionAllowed("Weixin","4.2.1.52",true));
            Assert(!WeChatAttachmentTrial.ClientVersionAllowed("WXWork","4.2.1.52",true));
        });
        Test("附件规则拒绝更换测试文件名和资产标识", () => {
            var part = new ContentPart {Kind="file",Name="验收测试文件.txt",Asset="1234567890abcdef1234567890abcdef.txt"};
            Assert(WeChatAttachmentTrial.FixtureHash(part) != null);
            part.Asset = "other.txt";
            Assert(WeChatAttachmentTrial.FixtureHash(part) == null);
            part.Asset = "1234567890abcdef1234567890abcdef.txt"; part.Name = "其他文件.txt";
            Assert(WeChatAttachmentTrial.FixtureHash(part) == null);
        });
        Test("企微只读诊断：取实时光标矩形内部点并拒绝无效光标矩形", () => {
            Assert(WeComFocusDiagnostic.CaretSamplePoint(438, 639, 439, 658) == (438, 648));
            Assert(WeComFocusDiagnostic.CaretSamplePoint(212, 27, 213, 46) == (212, 36));
            Assert(WeComFocusDiagnostic.CaretSamplePoint(-10, -9, -7, -5) == (-9, -8));
            Assert(WeComFocusDiagnostic.CaretSamplePoint(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue) == (-1, -1));
            Assert(WeComFocusDiagnostic.CaretSamplePoint(10, 20, 10, 30) == null);
            Assert(WeComFocusDiagnostic.CaretSamplePoint(10, 30, 11, 20) == null);
        });
        Test("模板上传识别固定列，必填缺失阻止整批导入", () => {
            var store = new LibraryStore(Path.Combine(root,"upload-template"));
            var before = File.ReadAllText(store.DataFile);
            var reject = new CsvImportDialog(CsvTransfer.Template+"合格,正文,分类,\r\n缺正文,,分类,\r\n",store,requireTemplate:true);
            Assert(reject.Result == null && File.ReadAllText(store.DataFile)==before);
            Throws(() => new CsvImportDialog("分类,正文\n测试,文字",store,requireTemplate:true));
            var accept = new CsvImportDialog(CsvTransfer.Template+"合格,正文,分类,二级\r\n",store,requireTemplate:true);
            Assert(accept.Result?.Rows.Single().CategoryPath == "分类 / 二级");
            Assert(File.ReadAllText(store.DataFile)==before);
        });
        Test("CSV 映射自定义列名且保留正文空白与表情", () => {
            var s = new LibraryStore(Path.Combine(root,"csv-mapping"));
            var text = "名称,回复,归类,备注\n映射样例,\"  第一行🙂\n第二行  \",新分类,标签";
            var before = File.ReadAllText(s.DataFile);
            var p = CsvTransfer.Preview(text,s,new CsvColumns(0,1,2,3));
            Assert(p.Rows.Single().Body == "  第一行🙂\n第二行  "); Assert(File.ReadAllText(s.DataFile) == before);
            CsvTransfer.Import(p,s); Assert(new LibraryStore(s.Root).Data.Entries.Last().PlainText == p.Rows[0].Body);
        });
        Test("CSV 不丢弃跨分类或不同标签的相同话术", () => {
            var s = new LibraryStore(Path.Combine(root,"csv-duplicates"));
            var p = CsvTransfer.Preview("标题,正文,分类,标签\n同名,相同正文,甲,A\n同名,相同正文,乙,A\n同名,相同正文,甲,B\n同名,相同正文,甲,A",s);
            Assert(p.Rows.Count == 3 && p.Duplicates == 1 && p.Lines.Count == 4);
            CsvTransfer.Import(p,s); Assert(CsvTransfer.Preview("标题,正文,分类,标签\n同名,相同正文,甲,A",s).Duplicates == 1);
        });
        Test("文字表格只导入当前分组且同名分类不会互相覆盖", () => {
            var s = new LibraryStore(Path.Combine(root,"csv-group-scope"));
            s.Change(d => d.Groups.Add(new SpeechGroup { Id = "test-company", Name = "测试公司分组" }));
            const string csv = "标题,正文,一级分类,二级分类\n分组隔离样例,测试内容,测试一级,测试二级";
            CsvTransfer.Import(CsvTransfer.Preview(csv,s),s);
            var dialog = new CsvImportDialog(csv,s,"test-company");
            var preview = dialog.Result!;
            Assert(preview.GroupId == "test-company" && preview.Rows.Count == 1);
            CsvTransfer.Import(preview,s);
            var reopened = new LibraryStore(s.Root);
            var groups = reopened.Data.Entries.Where(e=>e.Title=="分组隔离样例").Select(e =>
                reopened.Data.Categories.Single(c=>c.Id==e.CategoryId).GroupId).ToList();
            Assert(groups.Count == 2 && groups.Contains(null) && groups.Contains("test-company"));
            Assert(CsvTransfer.Preview(csv,reopened,groupId:"test-company").Duplicates == 1);
            Throws(() => CsvTransfer.Preview(csv,reopened,groupId:"missing"));
        });
        Test("Excel 导入：首张可见工作表保留空列、富文本、原始行号和公式缓存", () => {
            var path = Path.Combine(root, "visible-sheet.xlsx");
            WriteXlsxFixture(path);
            var sheet = XlsxTextTransfer.ReadFirstVisibleSheet(path);
            Assert(sheet.Name == "话术整理" && sheet.RowNumbers.SequenceEqual(new[] { 2, 3, 5, 7, 9, 12 }));
            Assert(sheet.Rows[0].SequenceEqual(new[] { "标题", "", "正文", "分类", "标签", "" }));
            Assert(sheet.Rows[1][2] == "  第一行🙂\n第二行  " && sheet.Rows[2][2] == "缓存文字_x000D_");

            var store = new LibraryStore(Path.Combine(root, "excel-preview"));
            var before = File.ReadAllBytes(store.DataFile);
            var dialog = new CsvImportDialog(sheet, store);
            var preview = dialog.Result!;
            Assert(preview.Rows.Count == 2 && preview.Duplicates == 1 && preview.Empty == 2);
            Assert(preview.Lines.Select(l => l.RowNumber).SequenceEqual(new[] { 3, 5, 7, 9, 12 }));
            Assert(preview.Rows[0].Category == "Excel分类" && preview.Rows[0].Tags == "标签🙂");
            Assert(File.ReadAllBytes(store.DataFile).SequenceEqual(before), "预览不应写入资料库");
            CsvTransfer.Import(preview, store);
            var reopened = new LibraryStore(store.Root);
            Assert(reopened.Data.Entries.Single(e => e.Title == "Excel多行").PlainText == "  第一行🙂\n第二行  ");
            Assert(reopened.Data.Entries.Single(e => e.Title == "有缓存公式").PlainText == "缓存文字_x000D_");
        });
        Test("Excel 导入：拒绝外部工作表、越界部件和冒充工作簿的普通文件", () => {
            var external = Path.Combine(root, "external-sheet.xlsx");
            WriteXlsxFixture(external, "https://example.invalid/sheet.xml", "External");
            Throws(() => XlsxTextTransfer.ReadFirstVisibleSheet(external));
            var outside = Path.Combine(root, "outside-sheet.xlsx");
            WriteXlsxFixture(outside, "../%2e%2e/outside.xml");
            Throws(() => XlsxTextTransfer.ReadFirstVisibleSheet(outside));
            var fake = Path.Combine(root, "wrong-format.xlsx");
            File.WriteAllText(fake, "标题,正文\n测试,内容");
            Throws(() => XlsxTextTransfer.ReadFirstVisibleSheet(fake));
        });
        Test("CSV 分级导出到新库保留层级与含斜杠的分类名", () => {
            var s = new LibraryStore(Path.Combine(root,"csv-hierarchy"));
            CsvTransfer.Import(CsvTransfer.Preview("标题,正文,一级分类,二级分类\n根条目,内容甲,甲 / 乙,\n子条目,内容乙,甲,乙",s),s);
            var destination = new LibraryStore(Path.Combine(root,"csv-hierarchy-restored"));
            CsvTransfer.Import(CsvTransfer.Preview(CsvTransfer.Export(s),destination),destination);
            var reopened = new LibraryStore(destination.Root);
            var a = reopened.Data.Entries.Single(e => e.Title == "根条目"); var b = reopened.Data.Entries.Single(e => e.Title == "子条目");
            Assert(a.CategoryId != b.CategoryId);
            Assert(reopened.Data.Categories.Single(c => c.Id == a.CategoryId).ParentId == null);
            var child = reopened.Data.Categories.Single(c => c.Id == b.CategoryId);
            Assert(child.Name == "乙" && reopened.Data.Categories.Single(c => c.Id == child.ParentId).Name == "甲");
        });
        Test("CSV 旧路径只在明确选择时拆分并标记无效行", () => {
            var s = new LibraryStore(Path.Combine(root,"csv-legacy")); var csv = "标题,正文,分类\n正常,正文,甲 / 乙\n过深,正文,甲 / 乙 / 丙\n空,,,";
            Assert(CsvTransfer.Preview(csv,s).Rows[0].Category == "甲 / 乙");
            var p = CsvTransfer.Preview(csv,s,new CsvColumns(0,1,2,-1,-1,true));
            Assert(p.Rows.Single().Subcategory == "乙" && p.Invalid == 1 && p.Empty == 1 && p.Lines.Count == 3);
        });
        Test("CSV 无效列映射拒绝且不修改资料", () => {
            var s = new LibraryStore(Path.Combine(root,"csv-invalid")); var before = File.ReadAllText(s.DataFile); var csv = "甲,乙\n一,二";
            Throws(() => CsvTransfer.Preview(csv,s,new CsvColumns(0,-1,-1,-1)));
            Throws(() => CsvTransfer.Preview(csv,s,new CsvColumns(0,0,-1,-1)));
            Throws(() => CsvTransfer.Preview(csv,s,new CsvColumns(0,8,-1,-1)));
            Throws(() => CsvTransfer.Preview(csv,s,new CsvColumns(-1,0,-1,-1,1)));
            Assert(File.ReadAllText(s.DataFile) == before);
        });
        Test("搜索优先完整标题、标题包含、标签、正文且清空后恢复手动顺序", () => {
            var s = new LibraryStore(Path.Combine(root,"search-ranking"));
            s.Change(d => {
                d.Entries.Clear(); var cat = d.Categories[0].Id;
                d.Entries.Add(new Entry { Title="说明",CategoryId=cat,Order=0,Parts=new(){new ContentPart {Text="报价说明"}} });
                d.Entries.Add(new Entry { Title="资料",CategoryId=cat,Order=1,Tags="报价",Parts=new(){new ContentPart {Text="其他正文"}} });
                d.Entries.Add(new Entry { Title="活动报价",CategoryId=cat,Order=2,Parts=new(){new ContentPart {Text="其他正文"}} });
                d.Entries.Add(new Entry { Title="报价",CategoryId=cat,Order=3,Parts=new(){new ContentPart {Text="其他正文"}} });
            });
            var before=File.ReadAllText(s.DataFile);
            Assert(s.Query("all","all","报价").Select(e=>e.Title).SequenceEqual(new[]{"报价","活动报价","资料","说明"}));
            Assert(s.Query("all","all","  ").Select(e=>e.Title).SequenceEqual(new[]{"说明","资料","活动报价","报价"}));
            Assert(File.ReadAllText(s.DataFile)==before);
        });
        Test("搜索相关排序保留多词筛选、收藏与类型条件", () => {
            var s = new LibraryStore(Path.Combine(root,"search-filters"));
            s.Change(d => {
                d.Entries.Clear(); var cat=d.Categories[0].Id;
                d.Entries.Add(new Entry { Title="方案",CategoryId=cat,Tags="年会",Favorite=true,Parts=new(){new ContentPart{Text="内容"}} });
                d.Entries.Add(new Entry { Title="方案 年会",CategoryId=cat,Parts=new(){new ContentPart{Text="内容"}} });
                d.Entries.Add(new Entry { Title="方案",CategoryId=cat,DeletedAt=DateTime.Now,Parts=new(){new ContentPart{Text="年会"}} });
            });
            Assert(s.Query("all","text","方案 年会").Count()==2);
            Assert(s.Query("favorites","text","方案 年会").Single().Favorite);
            Assert(!s.Query("all","file","方案 年会").Any());
            Assert(!s.Query("all","all","方案 不存在").Any());
        });
        Test("搜索长正文、附件名称和两级分类，改名后按当前路径匹配", () => {
            var store = new LibraryStore(Path.Combine(root, "search-long-content"));
            var parent = new Category { Name = "项目部" };
            var child = new Category { Name = "华南区", ParentId = parent.Id };
            var text = new string('例', 3600) + "\r\n末尾关键词🙂";
            var entry = new Entry { Id = "long-sample", CategoryId = child.Id, Title = "说明资料", Tags = "VIP", Favorite = true,
                Parts = new() { new ContentPart { Text = text }, new ContentPart { Kind = "file", Name = "合同原件.pdf", Asset = "fixture.pdf" } } };
            store.Change(library => {
                library.Categories.AddRange(new[] { parent, child });
                library.Entries.Add(entry);
                library.Entries.Add(new Entry { CategoryId = library.Categories[0].Id, Title = "项目部 华南区 合同原件 末尾关键词🙂 VIP", Parts = new() { new ContentPart { Text = "其他分类" } } });
            });
            var reopened = new LibraryStore(store.Root);
            var savedBytes = File.ReadAllBytes(reopened.DataFile);
            Assert(reopened.Query(parent.Id, "file", "项目部 华南区 合同原件 末尾关键词🙂 vip VIP").Single().Id == entry.Id);
            Assert(reopened.Query("favorites", "file", "项目部 末尾关键词🙂").Single().Id == entry.Id);
            Assert(File.ReadAllBytes(reopened.DataFile).SequenceEqual(savedBytes));
            reopened.Change(library => library.Categories.Single(c => c.Id == parent.Id).Name = "新部门");
            Assert(reopened.Query(parent.Id, "file", "新部门 华南区").Single().Id == entry.Id);
            Assert(!reopened.Query(parent.Id, "file", "项目部 华南区").Any());
        });
        Test("最近使用的查询分数优先，分数相同时保留使用时间顺序", () => {
            var store = new LibraryStore(Path.Combine(root, "search-recent-ranking"));
            var category = store.Data.Categories[0].Id;
            var date = new DateTime(2026, 11, 18);
            Entry Row(string id, string title, int order, int days) => new() { Id = id, Title = title, CategoryId = category,
                Order = order, UsedAt = date.AddDays(days), Parts = new() { new ContentPart { Text = "样本文字" } } };
            store.Change(library => library.Entries.AddRange(new[] { Row("first", "验收甲", 0, 1), Row("later", "验收乙", 1, 2), Row("exact", "验收", 2, 0) }));
            Assert(store.Query("recent", "all", "验收").Select(e => e.Id).SequenceEqual(new[] { "exact", "later", "first" }));
            Assert(store.Query("recent", "all", "").Select(e => e.Id).SequenceEqual(new[] { "later", "first", "exact" }));
        });
        Test("类型筛选上移下移跨越可见邻居，隐藏内容与其他分类不丢失", () => {
            foreach (var type in new[] { "image", "file", "text" })
            {
                var s = new LibraryStore(Path.Combine(root,"reorder-type-" + type));
                var category = s.Data.Categories[0].Id; var otherCategory = s.Data.Categories[1].Id;
                var hiddenType = type == "text" ? "file" : "text";
                ContentPart Part(string kind) => kind == "text" ? new ContentPart { Text="测试正文🙂" } : new ContentPart { Kind=kind,Asset="fixture.dat",Name="测试附件" };
                Entry Row(string id, string kind, int rank) => new() { Id=id,Title=id,CategoryId=category,Order=rank,Parts=new(){Part(kind)} };
                var a = Row("A",type,0); var outside = Row("外部",type,1); outside.CategoryId = otherCategory;
                var x = Row("隐藏X",hiddenType,2); var b = Row("B",type,3); b.Parts.Add(Part(hiddenType));
                var y = Row("隐藏Y",hiddenType,4); var c = Row("C",type,5);
                s.Change(d => d.Entries = new() { a,outside,x,b,y,c });
                var originalContent = s.Data.Entries.ToDictionary(e => e.Id,e => JsonSerializer.Serialize(new { e.Title,e.CategoryId,e.Parts }));
                Assert(s.ReorderEntry(b.Id,category,type,"",-1));
                Assert(s.Query(category,type,"").Select(e => e.Id).SequenceEqual(new[]{"B","A","C"}));
                Assert(s.Query("all","all","").Select(e => e.Id).SequenceEqual(new[]{"B","外部","A","隐藏X","隐藏Y","C"}));
                Assert(s.ReorderEntry(b.Id,category,type,"",1));
                Assert(s.Query(category,type,"").Select(e => e.Id).SequenceEqual(new[]{"A","B","C"}));
                Assert(s.ReorderEntry(b.Id,category,type,"",1));
                Assert(s.Query("all","all","").Select(e => e.Id).SequenceEqual(new[]{"A","外部","隐藏X","隐藏Y","C","B"}));
                var before = File.ReadAllText(s.DataFile);
                Assert(!s.ReorderEntry(b.Id,category,type,"",1) && !s.ReorderEntry(a.Id,category,type,"",-1));
                Assert(File.ReadAllText(s.DataFile) == before);
                var reopened = new LibraryStore(s.Root);
                Assert(reopened.Query(category,type,"").Select(e => e.Id).SequenceEqual(new[]{"A","C","B"}));
                Assert(reopened.Data.Entries.Count == originalContent.Count && reopened.Data.Entries.All(e => originalContent[e.Id] == JsonSerializer.Serialize(new { e.Title,e.CategoryId,e.Parts })));
            }
        });
        Test("父分类排序包含子类，重复序号及同名条目不挤动外部和回收站位置", () => {
            var s = new LibraryStore(Path.Combine(root,"reorder-parent"));
            var parent = s.Data.Categories[0].Id; var outside = s.Data.Categories[1].Id;
            var left = new Category { Name="子类甲",ParentId=parent }; var right = new Category { Name="子类乙",ParentId=parent };
            Entry Row(string id, string cat) => new() { Id=id,Title="同名",CategoryId=cat,Order=7,Parts=new(){new ContentPart{Text=id}} };
            var trash = Row("回收站",parent); trash.DeletedAt = DateTime.Now;
            s.Change(d => { d.Categories.AddRange(new[]{left,right}); d.Entries = new() { Row("外部一",outside),Row("父条目",parent),trash,Row("子甲",left.Id),Row("外部二",outside),Row("子乙",right.Id) }; });
            Assert(s.ReorderEntry("子乙",parent,"all","",-1));
            Assert(s.Query(parent,"all","").Select(e => e.Id).SequenceEqual(new[]{"父条目","子乙","子甲"}));
            var reopened = new LibraryStore(s.Root);
            Assert(reopened.Data.Entries.OrderBy(e => e.Order).ThenBy(e => e.Title).Select(e => e.Id).SequenceEqual(new[]{"外部一","父条目","回收站","子乙","外部二","子甲"}));
            Assert(reopened.Data.Entries.Select(e => e.Order).Distinct().Count() == 6);
            Assert(reopened.Query(left.Id,"all","").Single().Id == "子甲" && reopened.Query(right.Id,"all","").Single().Id == "子乙");
        });
        Test("收藏与全部视图保留手动排序，未收藏和已删除资料不换位置", () => {
            var s = new LibraryStore(Path.Combine(root,"reorder-favorites")); var cat = s.Data.Categories[0].Id;
            Entry Row(string id, int rank, bool favorite) => new() { Id=id,Title=id,CategoryId=cat,Order=rank,Favorite=favorite,Parts=new(){new ContentPart{Text=id}} };
            var trash = Row("已删除",3,true); trash.DeletedAt = DateTime.Now;
            s.Change(d => d.Entries = new() { Row("A",0,true),Row("未收藏",1,false),Row("B",2,true),trash,Row("C",4,true) });
            Assert(s.ReorderEntry("C","favorites","all","",-1));
            Assert(s.Data.Entries.OrderBy(e => e.Order).Select(e => e.Id).SequenceEqual(new[]{"A","未收藏","C","已删除","B"}));
            Assert(s.Query("favorites","all","").Select(e => e.Id).SequenceEqual(new[]{"A","C","B"}));
            Assert(s.ReorderEntry("A","all","all","",1));
            Assert(s.Data.Entries.OrderBy(e => e.Order).Select(e => e.Id).SequenceEqual(new[]{"未收藏","A","C","已删除","B"}));
        });
        Test("搜索最近回收站及无效选择不排序也不保存", () => {
            var s = new LibraryStore(Path.Combine(root,"reorder-guards")); var id = s.Data.Entries[0].Id;
            var before = File.ReadAllText(s.DataFile);
            Assert(!s.ReorderEntry(id,"all","all","首次",1));
            Assert(!s.ReorderEntry(id,"all","all"," ",1));
            Assert(!s.ReorderEntry(id,"recent","all","",1));
            Assert(!s.ReorderEntry(id,"trash","all","",1));
            Assert(!s.ReorderEntry("missing","all","all","",1));
            Assert(!s.ReorderEntry(id,"all","image","",1));
            Throws(() => s.ReorderEntry(id,"all","all","",0));
            Assert(File.ReadAllText(s.DataFile) == before);
        });
        Test("编辑图片保存为可重新打开的独立PNG", () => {
            var s=new LibraryStore(Path.Combine(root,"editor-image"));
            var image=System.Windows.Media.Imaging.BitmapSource.Create(2,2,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[]{255,0,0,255,0,255,0,255,0,0,255,255,255,255,255,255},8);
            var assets = new EditorAssets(s);
            var part=assets.AddImage(image);
            s.Change(d=>d.Entries.Add(new Entry { Title="粘贴图片",CategoryId=d.Categories[0].Id,Parts=new(){part} }));
            assets.FinishDraft();
            var reopened=new LibraryStore(s.Root); var bitmap=MainWindow.LoadBitmap(reopened.AssetPath(reopened.Data.Entries.Last().Parts.Single()));
            Assert(bitmap.PixelWidth==2 && bitmap.PixelHeight==2);
            byte[] pixels=new byte[16]; bitmap.CopyPixels(pixels,8,0); Assert(pixels[0]==255 && pixels[7]==255);
        });
        Test("替换附件保留顺序与原件，失败不改草稿，放弃不改已存条目", () => {
            var s=new LibraryStore(Path.Combine(root,"editor-replace"));
            var oldPath=Path.Combine(root,"old-attachment.txt"); var newPath=Path.Combine(root,"new-attachment.txt"); File.WriteAllText(oldPath,"旧附件"); File.WriteAllText(newPath,"新附件");
            var oldPart=s.ImportAsset(oldPath,"file"); var entry=new Entry { Title="组合替换",CategoryId=s.Data.Categories[0].Id,Parts=new(){new ContentPart{Text="前"},oldPart,new ContentPart{Text="后"}} };
            s.Change(d=>d.Entries.Add(entry)); var draft=LibraryStore.Clone(entry); var before=File.ReadAllText(s.DataFile);
            var assets = new EditorAssets(s);
            Throws(()=>assets.Replace(draft,draft.Parts[1],Path.Combine(root,"missing-file.txt")));
            Assert(draft.Parts[1].Asset==oldPart.Asset);
            assets.Replace(draft,draft.Parts[1],newPath);
            Assert(draft.Parts[0].Text=="前" && draft.Parts[2].Text=="后" && draft.Parts.Count==3);
            Assert(File.ReadAllText(s.AssetPath(draft.Parts[1]))=="新附件" && File.ReadAllText(s.AssetPath(oldPart))=="旧附件");
            var draftCopy = s.AssetPath(draft.Parts[1]);
            assets.FinishDraft();
            Assert(!File.Exists(draftCopy) && File.ReadAllText(newPath) == "新附件" && File.ReadAllText(s.AssetPath(oldPart)) == "旧附件");
            Assert(File.ReadAllText(s.DataFile)==before && new LibraryStore(s.Root).Data.Entries.Last().Parts[1].Asset==oldPart.Asset);
        });
        Test("损坏图片替换被拒绝，草稿、已存资料和原图片均不变", () => {
            var s = new LibraryStore(Path.Combine(root,"editor-invalid-image"));
            var image = System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[]{30,100,220,255},4);
            var assets = new EditorAssets(s);
            var original = assets.AddImage(image);
            var entry = new Entry { Title="保留原图",CategoryId=s.Data.Categories[0].Id,Parts=new(){new ContentPart{Text="前文"},original,new ContentPart{Text="后文"}} };
            s.Change(d=>d.Entries.Add(entry));
            assets.FinishDraft();
            var draft=LibraryStore.Clone(entry); var draftBefore=JsonSerializer.Serialize(draft);
            var libraryBefore=File.ReadAllBytes(s.DataFile); var imageBefore=File.ReadAllBytes(s.AssetPath(original));
            var assetsBefore=Directory.GetFiles(s.Assets).OrderBy(x=>x).ToArray();
            var invalid=Path.Combine(root,"corrupt-replacement.png"); File.WriteAllText(invalid,"This is not a PNG image.");
            Throws(()=>assets.Replace(draft,draft.Parts[1],invalid));
            Assert(JsonSerializer.Serialize(draft)==draftBefore);
            Assert(File.ReadAllBytes(s.DataFile).SequenceEqual(libraryBefore));
            Assert(File.ReadAllBytes(s.AssetPath(original)).SequenceEqual(imageBefore));
            Assert(Directory.GetFiles(s.Assets).OrderBy(x=>x).SequenceEqual(assetsBefore));
            Assert(MainWindow.LoadBitmap(s.AssetPath(original)).PixelWidth==1);
        });
        Test("移除或替换草稿附件仅清理本编辑窗已无引用的副本", () => {
            var s = new LibraryStore(Path.Combine(root, "editor-copy-ownership"));
            var source = Path.Combine(root, "ownership-source.txt");
            File.WriteAllText(source, "原件");
            var kept = s.ImportAsset(source, "file");
            var otherEditor = new EditorAssets(s);
            var otherCopy = otherEditor.Import(source, "file");
            var assets = new EditorAssets(s);
            var first = assets.Import(source, "file");
            var firstPath = s.AssetPath(first);
            var duplicate = LibraryStore.Clone(first);
            var draft = new Entry { Parts = new() { first, duplicate, kept } };
            assets.Remove(draft, first);
            Assert(File.Exists(firstPath));
            assets.Replace(draft, duplicate, source);
            var replacementPath = s.AssetPath(draft.Parts[0]);
            Assert(!File.Exists(firstPath) && File.Exists(replacementPath));
            assets.Remove(draft, kept);
            assets.FinishDraft();
            Assert(!File.Exists(replacementPath));
            Assert(File.Exists(source) && File.Exists(s.AssetPath(kept)) && File.Exists(s.AssetPath(otherCopy)));
            otherEditor.FinishDraft();
        });
        Test("附件保存失败后可以重试，连续新增和回收站附件均保留已存副本", () => {
            var s = new LibraryStore(Path.Combine(root, "editor-copy-save-retry"));
            var source = Path.Combine(root, "retry-source.txt");
            File.WriteAllText(source, "保留这份附件");
            var assets = new EditorAssets(s);
            var first = assets.Import(source, "file");
            var draft = new Entry { Title = "重试附件", CategoryId = "无效分类", Parts = new() { first } };
            var before = File.ReadAllBytes(s.DataFile);
            Throws(() => s.SaveEntry(draft, Array.Empty<Category>(), null));
            Assert(File.ReadAllBytes(s.DataFile).SequenceEqual(before) && File.Exists(s.AssetPath(first)));
            draft.CategoryId = s.Data.Categories[0].Id;
            var saved = s.SaveEntry(draft, Array.Empty<Category>(), null);
            s.MoveEntryToTrash(saved.Id);
            assets.FinishDraft();
            var abandoned = assets.Import(source, "file");
            var abandonedPath = s.AssetPath(abandoned);
            assets.FinishDraft();
            var reopened = new LibraryStore(s.Root);
            var trashed = reopened.Data.Entries.Single(e => e.Id == saved.Id);
            Assert(trashed.DeletedAt != null && File.ReadAllText(reopened.AssetPath(trashed.Parts.Single())) == "保留这份附件");
            Assert(!File.Exists(abandonedPath) && File.Exists(source));
        });
        Test("写入附件中途失败不留下半成品，也不改动原有副本", () => {
            var s = new LibraryStore(Path.Combine(root, "editor-copy-write-failure"));
            var source = Path.Combine(root, "copy-failure-original.txt");
            File.WriteAllText(source, "原资料");
            var original = s.ImportAsset(source, "file");
            var known = Directory.GetFiles(s.Assets);
            using var failingSource = new InterruptedAssetStream();
            Throws(() => s.WriteAssetCopy(failingSource, "file", "本次读取失败.txt"));
            Assert(Directory.GetFiles(s.Assets).SequenceEqual(known));
            Assert(File.ReadAllText(s.AssetPath(original)) == "原资料");
        });
        Test("导入预览最小窗口布局与正文按钮可见", () => {
            var s=new LibraryStore(Path.Combine(root,"csv-layout"));
            var window=new CsvImportDialog("标题,正文,一级分类,二级分类\n预览,第一行🙂,一级,二级",s);
            LayoutChecks.CheckDialog(window,684,560,Path.Combine(root,"csv-preview-min.png"),"确认导入 1 条","取消");
        });
        Test("新增话术的小窗和日常尺寸都能显示工具栏与保存按钮", () => {
            var s=new LibraryStore(Path.Combine(root,"editor-layout"));
            LayoutChecks.CheckDialog(new EntryEditor(s,null,s.Data.Categories[0].Id),480,510,Path.Combine(root,"editor-min.png"),"＋ 新建分类","自定义颜色","图片","确定","取消");
            int previewArg = Array.IndexOf(args,"--editor-preview");
            var preview = previewArg >= 0 && args.Length > previewArg + 1 ? args[previewArg + 1] : Path.Combine(root,"editor-preview.png");
            LayoutChecks.CheckDialog(new EntryEditor(s,null,s.Data.Categories[0].Id),602,620,preview,"表情","日期","图片","自定义颜色","文件","保存并继续新增","确定","取消");
        });
        Test("新增及修改统一彩虹色板与自定义色，保留历史颜色和标签", () => EditorRevisionChecks.ColorsAndLayout(root));
        Test("富文本在光标处粘图，文件独立显示并可移除", () => EditorRevisionChecks.PasteDropAndRemove(root));
        Test("纯图话术重开支持图前、图后输入和续贴，空框不入库且备份能恢复", () => EditorRevisionChecks.ImageOnly(root));
        Test("旧话术图文与附件保持兼容，支持继续内联插图", () => EditorRevisionChecks.InsertBeforePicture(root));
        Test("图文布局：沿用旧版段落，保存与备份内联意图，微信填入保持对应边界", () => EditorRevisionChecks.ImageParagraphs(root));
        Test("八款插画主题同步到设置、编辑、分类与导入窗口", () => EditorRevisionChecks.DialogThemes(root));
        Test("搜索浮层保留原列表、前十条、编号、图文、显示全部、关闭与底部入口", () => SidebarChecks.SearchSheet(root));
        Test("聊天首条：主列表和搜索浮层命中实际文字行，重复第二击不重放",()=>SidebarChecks.FirstTextRows(root));
        Test("搜索覆盖当前分组所有一级和折叠二级，隔离其他组与回收站，保留历史", () => SidebarChecks.GroupSearch(root));
        Test("八款插画主题的删除弹窗与默认取消保护", () => SidebarChecks.PromptThemes(root));
        Test("八款插画主题默认值、五个旧值迁移及手动选择重开持久化", () => ThemeChecks.PreferencesRoundTrip(root));
        Test("八款插画主题的文字、选择、搜索及菜单对比度", ThemeChecks.Contrast);
        Test("八款主题菜单切换、插画资源、同图对照与子窗口继承", () => ThemeChecks.Preview(root));
        Test("分组、分类与话术顺序持久化", () => QuickHelperPersistenceTests.Run(root));
        Test("修改话术复刻版的大窗和最小窗口保留图文与操作按钮", () => {
            var s=new LibraryStore(Path.Combine(root,"reference-editor-layout"));
            var imageIndex=Array.IndexOf(args,"--edit-preview-image");
            var entry = new Entry { Title="年会主题活动体验", CategoryId=s.Data.Categories[0].Id,Parts=new() {
                new ContentPart { Text="年会活动体验\n1、打开我的活动，选择创建活动。" },
                new ContentPart { Text="2、选择年会主题活动模板，进入体验。" }
            }};
            if(imageIndex>=0 && args.Length>imageIndex+1) entry.Parts.Insert(1,s.ImportAsset(args[imageIndex+1],"image"));
            var outputIndex=Array.IndexOf(args,"--edit-preview");
            var output=outputIndex>=0 && args.Length>outputIndex+1?args[outputIndex+1]:Path.Combine(root,"edit-reference.png");
            LayoutChecks.CheckDialog(new EntryEditor(s,entry,entry.CategoryId),600,620,output,"表情","日期","图片","颜文字","文件","取消","确定");
            LayoutChecks.CheckDialog(new EntryEditor(s,entry,entry.CategoryId),560,450,Path.Combine(root,"edit-reference-min.png"),"图片","取消","确定");
        });
        Test("新增话术可在光标插入表情并保存换行", () => LayoutChecks.CheckInlineComposer(new LibraryStore(Path.Combine(root,"composer-insert"))));
        Test("双击偏好可保存重开，旧设置兼容，未知值退回预览", () => {
            var s=new LibraryStore(Path.Combine(root,"doubleclick-settings"));
            foreach(var mode in new[]{"preview","copy","fill"}) { s.Change(d=>d.Settings.DoubleClickAction=mode); Assert(new LibraryStore(s.Root).Data.Settings.DoubleClickAction==mode); }
            s.Change(d=>d.Settings.DoubleClickAction="unexpected"); Assert(new LibraryStore(s.Root).Data.Settings.DoubleClickAction=="preview");
            var old=System.Text.Json.JsonSerializer.Deserialize<Preferences>("{}")!; Assert(old.DoubleClickAction=="fill");
        });
        var store = new LibraryStore(Path.Combine(root,"original"));
        Test("首次启动建立资料库，重开不重复初始化", () => { Assert(store.Data.Entries.Count == 6); Assert(new LibraryStore(store.Root).Data.Entries.Count == 6); });
        Test("编辑器图文及纯附件均校验必填标题，不再自动生成标题", () => {
            var library = new LibraryStore(Path.Combine(root, "editor-titles"));
            var path = Path.Combine(root, "年会活动主持流程和完整执行安排资料（最终供客户确认版本）.txt");
            File.WriteAllText(path, "测试附件");
            var attachment = library.ImportAsset(path, "file");
            var prefix = new string('字', 31);
            const string emoji = "👩🏽‍💻";
            var draft = new Entry { CategoryId = library.Data.Categories[0].Id, Parts = new() {
                attachment, new ContentPart { Text = "  \r\n " }, new ContentPart { Text = prefix + emoji + "\r\n后文" }
            } };
            var fileDraft = new Entry { Title="  ", CategoryId = draft.CategoryId, Parts = new() { attachment } };
            var before = File.ReadAllBytes(library.DataFile);
            Throws(() => library.SaveEntry(draft, Array.Empty<Category>(), null));
            Throws(() => library.SaveEntry(fileDraft, Array.Empty<Category>(), null));
            Assert(before.SequenceEqual(File.ReadAllBytes(library.DataFile)));
            draft.Title = "  " + prefix + emoji + "  "; fileDraft.Title = "附件";
            var mixed = library.SaveEntry(draft, Array.Empty<Category>(), null);
            var fileOnly = library.SaveEntry(fileDraft, Array.Empty<Category>(), null);
            var reopened = new LibraryStore(library.Root);
            Assert(reopened.Data.Entries.Single(e => e.Id == mixed.Id).Title == prefix + emoji);
            Assert(reopened.Data.Entries.Single(e => e.Id == fileOnly.Id).Title == "附件");
            Assert(draft.Parts.Count == 3 && mixed.Parts.Count == 2);
        });
        Test("编辑器连续插入保留新增顺序及其他分类的原有顺序", () => {
            var library = new LibraryStore(Path.Combine(root, "editor-insert-order"));
            var original = library.Query("all", "all", "").ToArray();
            var anchor = original[0];
            Entry Insert(string text, string category, string previous) => library.SaveEntry(
                new Entry { Title = text, CategoryId = category, Parts = new() { new ContentPart { Text = text } } }, Array.Empty<Category>(), previous);
            var first = Insert("第一条插入", anchor.CategoryId, anchor.Id);
            var second = Insert("第二条插入", anchor.CategoryId, first.Id);
            var other = Insert("选了不同分类，则追加到末尾", original[^1].CategoryId, second.Id);
            var reopened = new LibraryStore(library.Root);
            var expected = new[] { anchor, first, second }.Concat(original.Skip(1)).Append(other);
            Assert(reopened.Query("all", "all", "").Select(e => e.Id).SequenceEqual(expected.Select(e => e.Id)));
        });
        Test("编辑器连续点击保存并继续新增后保留分类与录入顺序", () =>
            LayoutChecks.CheckContinuousInsertion(new LibraryStore(Path.Combine(root, "editor-continue-button"))));
        Test("保存失败保留编辑内容，暂存分类不提前写入", () => {
            var library = new LibraryStore(Path.Combine(root, "editor-save-rollback"));
            var pending = new Category { Name = "暂存分类" };
            var draft = new Entry { Title = "原草稿", CategoryId = pending.Id, Parts = new() { new ContentPart { Text = "原草稿" } } };
            var before = File.ReadAllText(library.DataFile);
            Throws(() => library.SaveEntry(draft, new[] { pending, pending }, null));
            Assert(File.ReadAllText(library.DataFile) == before && library.Data.Categories.All(c => c.Id != pending.Id));
            Assert(draft.Title == "原草稿" && draft.PlainText == "原草稿");
            var saved = library.SaveEntry(draft, new[] { pending }, null);
            var reopened = new LibraryStore(library.Root);
            Assert(reopened.Data.Categories.Count(c => c.Id == pending.Id) == 1 && reopened.Data.Entries.Single(e => e.Id == saved.Id).Title == "原草稿");
        });
        var entry = new Entry { Title = "测试：中文与换行", CategoryId = store.Data.Categories[0].Id, Tags = "测试 标签", Parts = new() { new ContentPart { Text = "您好🙂\r\n第二行 https://example.org/" } } };
        Test("新增和编辑持久化、中文链接表情完整", () => { store.Change(d => d.Entries.Add(entry)); store.Change(d => d.Entries.First(e => e.Id == entry.Id).Title = "保存后标题"); var saved = new LibraryStore(store.Root).Data.Entries.First(e => e.Id == entry.Id); Assert(saved.Title == "保存后标题" && saved.PlainText == entry.PlainText); });
        Test("无效修改事务回滚，不损坏磁盘", () => { var before = File.ReadAllText(store.DataFile); Throws(() => store.Change(d => d.Entries.Add(new Entry()))); Assert(File.ReadAllText(store.DataFile) == before); Assert(store.Data.Entries.All(e => e.Parts.Count > 0)); });
        Test("搜索标题、正文、标签，多关键词与空结果", () => { Assert(store.Query("all","all","保存后").Single().Id == entry.Id); Assert(store.Query("all","all","测试 第二行").Single().Id == entry.Id); Assert(!store.Query("all","all","不存在的随机关键词").Any()); });
        Test("收藏及最近使用视图", () => { store.Change(d => { var e = d.Entries.First(x => x.Id == entry.Id); e.Favorite = true; e.UsedAt = DateTime.Now; }); Assert(store.Query("favorites","all","").Any(e => e.Id == entry.Id)); Assert(store.Query("recent","all","").First().Id == entry.Id); });
        Test("回收站、恢复与普通列表隔离", () => { store.MoveEntryToTrash(entry.Id); Assert(!store.Query("all","all","").Any(e => e.Id == entry.Id)); Assert(store.Query("trash","all","").Single().Id == entry.Id); store.RestoreEntry(entry.Id); Assert(store.Query("all","all","").Any(e => e.Id == entry.Id)); });
        Test("两级分类查询与禁止循环分类", () => { var child = new Category { Name = "子分类", ParentId = store.Data.Categories[0].Id }; store.Change(d => { d.Categories.Add(child); d.Entries.First(e => e.Id == entry.Id).CategoryId = child.Id; }); Assert(store.Query(store.Data.Categories[0].Id,"all","").Any(e => e.Id == entry.Id)); Throws(() => store.Change(d => d.Categories[0].ParentId = child.Id)); });
        Test("删除空分类会保存，非空分类、子分类及最后一个分类受保护", () =>
        {
            var categories = new LibraryStore(Path.Combine(root,"category-guards"));
            var empty = new Category { Name = "空分类" };
            categories.Change(d => d.Categories.Add(empty));
            categories.DeleteEmptyCategory(empty.Id);
            Assert(categories.Data.Categories.All(c => c.Id != empty.Id));
            Assert(new LibraryStore(categories.Root).Data.Categories.All(c => c.Id != empty.Id));
            Throws(() => categories.DeleteEmptyCategory(categories.Data.Entries[0].CategoryId));
            var trashEntry = categories.Data.Entries.First(e => e.CategoryId == categories.Data.Categories[1].Id);
            categories.MoveEntryToTrash(trashEntry.Id);
            Throws(() => categories.DeleteEmptyCategory(trashEntry.CategoryId));
            var parent = categories.Data.Categories[0];
            categories.Change(d => d.Categories.Add(new Category { Name = "子分类", ParentId = parent.Id }));
            Throws(() => categories.DeleteEmptyCategory(parent.Id));
            var only = new LibraryStore(Path.Combine(root,"last-category"));
            var onlyId = only.Data.Categories[0].Id;
            only.Change(d => { d.Entries.Clear(); d.Categories.RemoveRange(1, d.Categories.Count - 1); });
            Throws(() => only.DeleteEmptyCategory(onlyId));
        });
        var source = Path.Combine(root,"资料.txt"); File.WriteAllText(source,"真实附件内容"); var part = store.ImportAsset(source,"file");
        Test("附件复制独立于原文件，组合顺序持久化", () => { store.Change(d => d.Entries.First(e => e.Id == entry.Id).Parts.Add(part)); File.Delete(source); Assert(File.ReadAllText(store.AssetPath(part)) == "真实附件内容"); var saved = new LibraryStore(store.Root).Data.Entries.First(e => e.Id == entry.Id); Assert(saved.Parts[0].Kind == "text" && saved.Parts[1].Kind == "file"); });
        Test("拖出附件只在按钮上按下并移动时启动一次", () => {
            var gesture = new AttachmentDragGesture();
            var start = new System.Windows.Point(25, 8);
            var movedRight = new System.Windows.Point(start.X + System.Windows.SystemParameters.MinimumHorizontalDragDistance + 1, start.Y);
            var movedDown = new System.Windows.Point(start.X, start.Y + System.Windows.SystemParameters.MinimumVerticalDragDistance + 1);
            Assert(gesture.TryPrepare(movedRight, false) == null && gesture.TryPrepare(movedRight, true) == null);
            gesture.Press(start);
            Assert(gesture.TryPrepare(start, true) == null);
            int first = gesture.TryPrepare(movedRight, true) ?? throw new Exception("应准备横向拖出。");
            Assert(gesture.TryPrepare(movedDown, true) == null && gesture.TryStart(first, true) && !gesture.TryStart(first, true));
            gesture.Press(start);
            Assert(gesture.TryPrepare(movedDown, false) == null && gesture.TryPrepare(movedDown, true) == null);
            gesture.Press(start);
            int released = gesture.TryPrepare(movedDown, true) ?? throw new Exception("应准备纵向拖出。");
            gesture.Reset();
            Assert(!gesture.TryStart(released, true));
            gesture.Press(start);
            int cancelled = gesture.TryPrepare(movedDown, true) ?? throw new Exception("应准备纵向拖出。");
            Assert(!gesture.TryStart(cancelled, false) && !gesture.TryStart(cancelled, true));
            gesture.Press(start);
            int stale = gesture.TryPrepare(movedDown, true) ?? throw new Exception("应准备纵向拖出。");
            gesture.Press(start);
            int current = gesture.TryPrepare(movedRight, true) ?? throw new Exception("应准备下一次拖出。");
            Assert(!gesture.TryStart(stale, true) && gesture.TryStart(current, true));
        });
        Test("复制条目独立编辑，不误删共享附件", () => { var copy = LibraryStore.Clone(store.Data.Entries.First(e => e.Id == entry.Id)); copy.Id = Guid.NewGuid().ToString("N"); store.Change(d => d.Entries.Add(copy)); store.Change(d => { d.Entries.First(e => e.Id == copy.Id).Parts[0].Text = "副本"; d.Entries.First(e => e.Id == copy.Id).DeletedAt = DateTime.Now; }); Assert(store.Data.Entries.First(e => e.Id == entry.Id).Parts[0].Text != "副本"); Assert(File.Exists(store.AssetPath(part))); });
        Test("附件传递保留中文原文件名与字节，不改变资料库", () => {
            var s=new LibraryStore(Path.Combine(root,"transfer-name"));
            var path=Path.Combine(root,"报价方案（终版）.txt"); File.WriteAllText(path,"中文资料🙂\n第二行");
            var asset=s.ImportAsset(path,"file"); var before=File.ReadAllText(s.DataFile);
            var transfer=s.TransferAssetPath(asset);
            Assert(Path.GetFileName(transfer)=="报价方案（终版）.txt");
            Assert(File.ReadAllBytes(transfer).SequenceEqual(File.ReadAllBytes(path)));
            Assert(transfer!=s.AssetPath(asset) && File.ReadAllText(s.DataFile)==before);
            Assert(s.TransferAssetPath(asset)==transfer);
        });
        Test("同名附件内容独立，源内容变化不覆盖先前待发送副本", () => {
            var s=new LibraryStore(Path.Combine(root,"transfer-collision"));
            var path=Path.Combine(root,"同名资料.txt"); File.WriteAllText(path,"第一份");
            var first=s.ImportAsset(path,"file"); var firstTransfer=s.TransferAssetPath(first);
            File.WriteAllText(path,"第二份"); var second=s.ImportAsset(path,"file"); var secondTransfer=s.TransferAssetPath(second);
            Assert(firstTransfer!=secondTransfer && Path.GetFileName(firstTransfer)==Path.GetFileName(secondTransfer));
            File.WriteAllText(s.AssetPath(first),"更新后的第一份"); var updated=s.TransferAssetPath(first);
            Assert(updated!=firstTransfer && File.ReadAllText(firstTransfer)=="第一份" && File.ReadAllText(secondTransfer)=="第二份");
            Assert(File.ReadAllText(updated)=="更新后的第一份");
        });
        Test("附件传递拒绝名称越界与设备名，原件不被改写", () => {
            var s=new LibraryStore(Path.Combine(root,"transfer-invalid-name"));
            var path=Path.Combine(root,"safe-transfer.txt"); File.WriteAllText(path,"原件内容"); var part=s.ImportAsset(path,"file");
            foreach(var bad in new[]{"../outside.txt","C:\\outside.txt","bad:name.txt","CON.txt","LPT1.log","COM¹.txt","..","","name. ","folder/file.txt"})
            {
                part.Name=bad; var transfer=s.TransferAssetPath(part);
                Assert(Path.GetFileName(transfer)=="附件.txt");
                Assert(Path.GetFullPath(transfer).StartsWith(Path.Combine(s.Root,"transfer-cache")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
                Assert(File.ReadAllText(s.AssetPath(part))=="原件内容");
            }
        });
        Test("传递副本损坏可恢复，完整备份不包含传递缓存", () => {
            var s=new LibraryStore(Path.Combine(root,"transfer-cache"));
            var path=Path.Combine(root,"缓存验收.txt"); File.WriteAllText(path,"完整原件"); var part=s.ImportAsset(path,"file");
            s.Change(d=>d.Entries.Add(new Entry{Title="附件",CategoryId=d.Categories[0].Id,Parts=new(){part}}));
            var transfer=s.TransferAssetPath(part); File.WriteAllText(transfer,"缓存被修改");
            Assert(File.ReadAllText(s.AssetPath(part))=="完整原件");
            Assert(File.ReadAllText(s.TransferAssetPath(part))=="完整原件");
            var zipPath=Path.Combine(root,"transfer-backup.zip"); s.Backup(zipPath);
            using var zip=ZipFile.OpenRead(zipPath);
            Assert(zip.Entries.Count==2 && zip.Entries.All(e=>!e.FullName.StartsWith("transfer-cache/")));
        });
        var backup = Path.Combine(root,"full.zip");
        Test("完整备份可在新目录恢复文字分类与附件", () => { store.Backup(backup); var target = new LibraryStore(Path.Combine(root,"restored")); target.Restore(backup); Assert(target.Data.Entries.Count == store.Data.Entries.Count); var restored = target.Data.Entries.First(e => e.Id == entry.Id).Parts[1]; Assert(File.ReadAllText(target.AssetPath(restored)) == "真实附件内容"); Assert(Directory.GetFiles(Path.Combine(target.Root,"backups")).Length == 1); });
        Test("备份缺失附件拒绝恢复且旧数据保留", () => { var bad = Path.Combine(root,"missing.zip"); using (var zip = ZipFile.Open(bad,ZipArchiveMode.Create)) zip.CreateEntryFromFile(store.DataFile,"library.json"); var before = File.ReadAllText(store.DataFile); Throws(() => store.Restore(bad)); Assert(File.ReadAllText(store.DataFile) == before); });
        Test("备份路径穿越拒绝", () => { var bad = Path.Combine(root,"unsafe.zip"); using (var zip = ZipFile.Open(bad,ZipArchiveMode.Create)) zip.CreateEntry("../escape.txt"); Throws(() => store.InspectBackup(bad)); Assert(!File.Exists(Path.Combine(root,"escape.txt"))); });
        Test("备份重复条目拒绝", () => { var bad = Path.Combine(root,"duplicate.zip"); using (var zip = ZipFile.Open(bad,ZipArchiveMode.Create)) { zip.CreateEntryFromFile(store.DataFile,"library.json"); zip.CreateEntryFromFile(store.DataFile,"library.json"); } Throws(() => store.InspectBackup(bad)); });
        Test("恢复预览锁定同一份备份，文件不能在确认前被替换", () => {
            var heldPath = Path.Combine(root, "held-restore.zip");
            var replacement = Path.Combine(root, "replacement-restore.zip");
            File.Copy(backup, heldPath);
            File.Copy(backup, replacement);
            var target = new LibraryStore(Path.Combine(root, "held-restore"));
            using (var stream = new FileStream(heldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var preview = target.InspectBackup(zip);
                Assert(preview.Entries.Any(e => e.Id == entry.Id));
                Throws(() => File.Move(replacement, heldPath, overwrite: true));
                target.Restore(zip);
                Assert(target.Data.Entries.Select(e => e.Id).SequenceEqual(preview.Entries.Select(e => e.Id)));
            }
            File.Move(replacement, heldPath, overwrite: true);
        });
        Test("备份附件字节损坏即使长度相同也拒绝，并清理本次提取副本", () => {
            var original = new LibraryStore(Path.Combine(root, "restore-crc-source"));
            var firstFile = Path.Combine(root, "restore-crc-first.bin");
            var secondFile = Path.Combine(root, "restore-crc-second.bin");
            File.WriteAllText(firstFile, "附件一正常");
            var expected = Encoding.ASCII.GetBytes("ReplyMate restore CRC test distinct payload");
            File.WriteAllBytes(secondFile, expected);
            var first = original.ImportAsset(firstFile, "file");
            var second = original.ImportAsset(secondFile, "file");
            original.Change(library => library.Entries[0].Parts.AddRange(new[] { first, second }));
            var path = Path.Combine(root, "modified-restore.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(original.DataFile, "library.json");
                zip.CreateEntryFromFile(original.AssetPath(first), "assets/" + first.Asset, CompressionLevel.NoCompression);
                zip.CreateEntryFromFile(original.AssetPath(second), "assets/" + second.Asset, CompressionLevel.NoCompression);
            }
            var bytes = File.ReadAllBytes(path);
            var offset = bytes.AsSpan().IndexOf(expected);
            Assert(offset >= 0, "找不到测试附件的原始字节。");
            bytes[offset] ^= 1;
            File.WriteAllBytes(path, bytes);

            var target = new LibraryStore(Path.Combine(root, "restore-crc-target"));
            var oldPart = target.ImportAsset(firstFile, "file");
            target.Change(library => library.Entries[0].Parts.Add(oldPart));
            var oldAssets = Directory.GetFiles(target.Assets);
            var oldJson = File.ReadAllBytes(target.DataFile);
            bool detected = false;
            try { target.Restore(path); }
            catch (InvalidDataException ex) { detected = ex.Message.Contains(second.Asset, StringComparison.Ordinal); }
            Assert(detected, "相同长度的损坏附件必须被检查出来。");
            Assert(File.ReadAllBytes(target.DataFile).SequenceEqual(oldJson));
            Assert(Directory.GetFiles(target.Assets).SequenceEqual(oldAssets));
            Assert(File.ReadAllText(target.AssetPath(oldPart)) == "附件一正常");
        });
        Test("恢复无法提交时保留原资料和附件，并清理刚提取的副本", () => {
            var target = new LibraryStore(Path.Combine(root, "restore-commit-failure"));
            var oldSource = Path.Combine(root, "restore-old.txt");
            File.WriteAllText(oldSource, "保存前的附件");
            var attachment = target.ImportAsset(oldSource, "file");
            target.Change(library => library.Entries[0].Parts.Add(attachment));
            var oldJson = File.ReadAllBytes(target.DataFile);
            var oldAssets = Directory.GetFiles(target.Assets);
            var previousData = target.Data;
            using (var lockedJson = new FileStream(target.DataFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                Throws(() => target.Restore(backup));
            Assert(ReferenceEquals(target.Data, previousData));
            Assert(File.ReadAllBytes(target.DataFile).SequenceEqual(oldJson));
            Assert(Directory.GetFiles(target.Assets).SequenceEqual(oldAssets));
            Assert(File.ReadAllText(target.AssetPath(attachment)) == "保存前的附件");
        });
        Test("损坏资料库启动失败、不覆盖原文件", () => { var bad = Path.Combine(root,"corrupt"); Directory.CreateDirectory(bad); var file = Path.Combine(bad,"library.json"); File.WriteAllText(file,"broken"); Throws(() => new LibraryStore(bad)); Assert(File.ReadAllText(file) == "broken"); });
        Test("附件路径穿越拒绝", () => { Throws(() => store.Change(d => d.Entries.First().Parts.Add(new ContentPart { Kind = "file", Asset = "../escape.txt" }))); });
        Test("CSV 引号换行和中文解析", () => { var rows = CsvTransfer.Parse("标题,正文\r\n\"问候,朋友\",\"第一行\n第二行\"\r\n"); Assert(rows[1][0] == "问候,朋友" && rows[1][1] == "第一行\n第二行"); Throws(() => CsvTransfer.Parse("\"未闭合")); });
        Test("CSV 预览跳过重复和空内容，导入持久保存", () => { var csv = "标题,正文,分类,标签\n新标题,新内容,导入分类,导入标签\n新标题,新内容,导入分类,导入标签\n空内容,,,"; var preview = CsvTransfer.Preview(csv,store); Assert(preview.Rows.Count == 1 && preview.Duplicates == 1 && preview.Empty == 1); CsvTransfer.Import(preview,store); Assert(new LibraryStore(store.Root).Query("all","all","导入标签").Count() == 1); Assert(CsvTransfer.Preview(csv,store).Duplicates == 2); });
        Test("CSV 导出防公式执行并保留换行", () => { store.Change(d => d.Entries.Add(new Entry { Title = "=1+1", CategoryId = d.Categories[0].Id, Parts = new() { new ContentPart { Text = "@formula\n下一行" } } })); var csv = CsvTransfer.Export(store); Assert(csv.Contains("'=1+1") && csv.Contains("'@formula")); Assert(CsvTransfer.Parse(csv).Count > 1); });
        Test("快捷键格式与目标软件识别", () => {
            Assert(DesktopLink.ParseHotkey("Ctrl+Alt+K",out var m,out var k) && k == 75 && (m & 3) == 3);
            Assert(!DesktopLink.ParseHotkey("K",out _,out _)); Assert(!DesktopLink.ParseHotkey("Ctrl+Alt+KK",out _,out _));
            Assert(DesktopLink.Supported("Weixin") && DesktopLink.Supported("WeChat"));
            Assert(DesktopLink.Supported("WXWork") == !AppEdition.WeChatOnly && DesktopLink.Supported("DingTalk") == !AppEdition.WeChatOnly);
            Assert(!DesktopLink.Supported("chrome"));
        });
        Test("旧版本恢复点保留", () => { Assert(File.Exists(store.DataFile + ".previous")); Assert(Directory.GetFiles(Path.Combine(store.Root,"recovery")).Length > 0); });
        Test("空分类资料库拒绝，不覆盖现有库", () => { var before = File.ReadAllText(store.DataFile); Throws(() => store.Change(d => { d.Entries.Clear(); d.Categories.Clear(); })); Assert(File.ReadAllText(store.DataFile) == before); });
        Test("重复备份可安全覆盖且不遗留写入文件", () => { store.Backup(backup); store.Backup(backup); Assert(store.InspectBackup(backup).Entries.Count == store.Data.Entries.Count); Assert(Directory.GetFiles(root,"*.writing").Length == 0); });
        Test("100%、125%、150%、200% 缩放的右侧吸附计算", () => { foreach (var scale in new[] { 1d,1.25,1.5,2 }) { int S(int v) => (int)(v*scale); var box = DockGeometry.Place(new PixelBox(S(50),S(80),S(600),S(650)),new PixelBox(0,0,S(1920),S(1080)),S(390),S(650),"right"); Assert(box.Left == S(650) && box.Top == S(80) && box.Height == S(650)); } });
        Test("右侧空间不足时换左侧，左侧不足时换右侧", () => { var right = DockGeometry.Place(new PixelBox(1200,80,650,700),new PixelBox(0,0,1920,1080),390,700,"right"); Assert(right.Left == 810); var left = DockGeometry.Place(new PixelBox(100,80,650,700),new PixelBox(0,0,1920,1080),390,700,"left"); Assert(left.Left == 750); });
        Test("负坐标副屏和任务栏边界", () => { var box = DockGeometry.Place(new PixelBox(-1800,200,800,800),new PixelBox(-1920,0,1920,1040),390,800,"right"); Assert(box.Left == -1000 && box.Top == 200); var bottom = DockGeometry.Place(new PixelBox(100,900,600,500),new PixelBox(0,0,1920,1040),390,650,"right"); Assert(bottom.Bottom == 1040); });
        Test("窗口过大时不越出屏幕，收起保持高度", () => { var screen = new PixelBox(0,0,800,600); var huge = DockGeometry.Place(new PixelBox(0,0,800,600),screen,1000,900,"right"); Assert(huge == screen); var compact = DockGeometry.Place(new PixelBox(100,80,300,400),screen,200,110,"right"); Assert(compact.Height == 110 && compact.Left == 400); });
        Test("吸附在窄屏裁宽后反复返回宽屏仍恢复用户宽度", () => {
            var preference = new DockWidthPreference(390);
            var target = new PixelBox(0,40,250,600);
            for (int i = 0; i < 20; i++)
            {
                var narrow = DockGeometry.Place(target,new PixelBox(0,0,300,800),DockGeometry.VisibleWidth(preference.Width,1,16),600,"right");
                Assert(narrow.Width == 300 && narrow.Left == 0);
                var restored = DockGeometry.Place(target,new PixelBox(0,0,1920,1040),DockGeometry.VisibleWidth(preference.Width,1,16),600,"right");
                Assert(restored.Width + 16 == 390 && restored.Left == target.Right && preference.Width == 390);
            }
        });
        Test("混合DPI往返保持逻辑宽度并使用目的屏任务栏边界", () => {
            var preference = new DockWidthPreference(390);
            foreach (double scale in new[] { 1d,1.5,1.25,2,1,2,1.5,1 })
            {
                int inset = (int)Math.Round(16*scale);
                var work = new PixelBox(-1920,32,1920,1008);
                var target = new PixelBox(-600,800,580,700);
                var box = DockGeometry.Place(target,work,DockGeometry.VisibleWidth(preference.Width,scale,inset),700,"right");
                Assert(box.Width + inset == (int)Math.Round(390*scale,MidpointRounding.AwayFromZero));
                Assert(box.Right == target.Left && box.Bottom == work.Bottom && box.Left >= work.Left && box.Top >= work.Top);
            }
        });
        Test("只移动或纵向缩放不会将吸附裁窄结果保存为新宽度", () => {
            var preference = new DockWidthPreference(390);
            preference.BeginUserMoveOrResize(300); preference.EndUserMoveOrResize(300);
            Assert(!preference.IsUserMovingOrSizing && preference.Width == 390);
            foreach (int edge in new[] { 3,6 })
            {
                preference.BeginUserMoveOrResize(300); preference.ObserveSizingEdge(edge); preference.EndUserMoveOrResize(300);
                Assert(preference.Width == 390);
            }
            preference.ObserveSizingEdge(2); preference.EndUserMoveOrResize(300);
            Assert(preference.Width == 390);
        });
        Test("用户横向和角落缩放更新宽度并跨DPI保留", () => {
            var preference = new DockWidthPreference(390);
            foreach (int edge in new[] { 1,2,4,5,7,8 })
            {
                double wanted = 420 + edge;
                preference.BeginUserMoveOrResize(preference.Width); preference.ObserveSizingEdge(edge);
                Assert(preference.IsUserMovingOrSizing);
                preference.EndUserMoveOrResize(wanted);
                Assert(!preference.IsUserMovingOrSizing && preference.Width == wanted);
                Assert(DockGeometry.VisibleWidth(preference.Width,2,32) + 32 == wanted*2);
            }
        });
        Test("角落拖动只改高度或取消拖动时保留原宽度", () => {
            var preference = new DockWidthPreference(540);
            foreach (double unchanged in new[] { 360d, 360.5 })
            {
                preference.BeginUserMoveOrResize(360);
                preference.ObserveSizingEdge(8);
                preference.EndUserMoveOrResize(unchanged);
                Assert(preference.Width == 540);
            }
        });
        Test("重开定位保留负坐标副屏上的有效像素位置", () => {
            var anchor = new System.Drawing.Point(-1700, -850);
            var workArea = new PixelBox(-1920, -900, 1920, 880);
            foreach (double scale in new[] { 1d, 1.25, 1.5 })
            {
                int size = (int)(500 * scale);
                Assert(DockGeometry.ClampWindowPosition(anchor, workArea, size, size) == anchor);
            }
        });
        Test("重开按目的屏尺寸避开任务栏，断开的副屏坐标回到可用区域", () => {
            var anchor = new System.Drawing.Point(3300, 820);
            var workArea = new PixelBox(1920, 48, 1536, 816);
            Assert(DockGeometry.ClampWindowPosition(anchor, workArea, 400, 500) == new System.Drawing.Point(3056, 364));
            Assert(DockGeometry.ClampWindowPosition(anchor, workArea, 600, 750) == new System.Drawing.Point(2856, 114));
            var disconnected = new System.Drawing.Point(-1600, 880);
            var primary = new PixelBox(0, 0, 1920, 1032);
            Assert(DockGeometry.ClampWindowPosition(disconnected, primary, 585, 760) == new System.Drawing.Point(0, 272));
        });
        Test("重开遇到比工作区大的窗口时保留可操作的顶部", () => {
            var workArea = new PixelBox(-800, 48, 800, 552);
            var anchor = new System.Drawing.Point(-200, 300);
            Assert(DockGeometry.ClampWindowPosition(anchor, workArea, 900, 760) == new System.Drawing.Point(-800, 48));
        });
        Test("150% 副屏把停靠和浮动的实际高度限制在工作区，收起高度固定", () => {
            const int workAreaHeight = 816;
            const int verticalFrame = 12;
            const double scale = 1.5;
            var floatingMin = DockGeometry.FitMinimumHeight(WindowHeightPreference.ExpandedMinimum, scale, workAreaHeight);
            var dockedMin = DockGeometry.FitMinimumHeight(WindowHeightPreference.ExpandedMinimum, scale, workAreaHeight + verticalFrame);
            Assert(floatingMin == 544 && dockedMin == 552);
            Assert(DockGeometry.FitOuterHeight(760, scale, workAreaHeight) == 816);
            Assert(DockGeometry.FitOuterHeight(WindowHeightPreference.CollapsedHeight, scale, workAreaHeight) == 165);
            Assert(DockGeometry.FitMinimumHeight(WindowHeightPreference.ExpandedMinimum, 1, 1032) == 600);
            Assert(DockGeometry.FitOuterHeight(760, 1, 1032) == 760);
        });
        Test("窗口自动限高和收起不覆盖首选高度，手动拉高才更新", () => {
            var preference = new WindowHeightPreference(790);
            preference.BeginUserMoveOrResize(790);
            preference.EndUserMoveOrResize(544, false);
            preference.BeginUserMoveOrResize(544);
            preference.ObserveSizingEdge(8);
            preference.EndUserMoveOrResize(525, false);
            preference.BeginUserMoveOrResize(110);
            preference.ObserveSizingEdge(6);
            preference.EndUserMoveOrResize(780, true);
            Assert(preference.Height == 790);
            preference.BeginUserMoveOrResize(790);
            preference.ObserveSizingEdge(6);
            preference.EndUserMoveOrResize(820, false);
            Assert(preference.Height == 820);
        });
        Test("旧窗口坐标可继续读取，新像素位置保存后重开且保留旧坐标", () => {
            var legacyRoot = Path.Combine(root, "legacy-window-position");
            Directory.CreateDirectory(legacyRoot);
            var file = Path.Combine(legacyRoot, "library.json");
            const string oldJson = """
                {
                  "Version": 1,
                  "Categories": [{ "Id": "old", "Name": "旧分类" }],
                  "Settings": { "Width": 420, "Left": -845.5, "Top": -108.5 }
                }
                """;
            File.WriteAllText(file, oldJson);
            var legacy = new LibraryStore(legacyRoot);
            Assert(legacy.Data.Settings.WindowPositionPixels == null && File.ReadAllText(file) == oldJson);
            legacy.Change(d => { d.Settings.WindowLeftPixels = -1268; d.Settings.WindowTopPixels = -163; });
            var restored = new LibraryStore(legacyRoot).Data.Settings;
            Assert(restored.WindowPositionPixels == new System.Drawing.Point(-1268, -163));
            Assert(restored.Left == -845.5 && restored.Top == -108.5 && restored.Width == 420);
            var partial = JsonSerializer.Deserialize<Preferences>("""{"WindowLeftPixels":-1268}""", LibraryStore.Json);
            Assert(partial?.WindowPositionPixels == null);
        });
        Test("发送前核对兼容换行但不忽略正文差异", () => { Assert(DesktopLink.NormalizeDraft("你好\r\n第二行\r\n") == DesktopLink.NormalizeDraft("你好\n第二行")); Assert(DesktopLink.NormalizeDraft("你好 ") != DesktopLink.NormalizeDraft("你好")); Assert(DesktopLink.NormalizeDraft("草稿你好") != DesktopLink.NormalizeDraft("你好")); });
        Test("填入入口要求有效资料、目标和输入框，组合资料按段填入", () =>
        {
            var item = new Entry { Title = "单段", CategoryId = store.Data.Categories[0].Id, Parts = new() { new ContentPart { Text = "文字" } } };
            Assert(!DeliveryChecks.CanFillEntry(null, true, true));
            Assert(!DeliveryChecks.CanFillEntry(item, false, true));
            Assert(!DeliveryChecks.CanFillEntry(item, true, false));
            Assert(DeliveryChecks.CanFillEntry(item, true, true));
            item.Parts.Add(new ContentPart { Kind = "file", Asset = part.Asset, Name = part.Name });
            Assert(!DeliveryChecks.CanFillEntry(item, true, true));
            Assert(DeliveryChecks.CanFillPart(item, true, true));
            item.DeletedAt = DateTime.Now;
            Assert(!DeliveryChecks.CanFillPart(item, true, true));
        });
        Test("右键首开保留同一菜单，空白处不沿用旧选择", () => LayoutChecks.CheckMenuTargets(new LibraryStore(Path.Combine(root,"row-menu"))));
        Test("工具栏增高、悬停箭头、临时反馈及分段操作不挤占列表", () => SidebarChecks.Layout(root));
        Test("主菜单精简，主题覆盖预览，菜单也可切换分组", () => SidebarChecks.GroupsAndMenus(root));
        Test("托盘图标资源及打开退出菜单（不注册到桌面）", () => SidebarChecks.Tray(root));
        Test("检查更新：预览版数值排序、正式通道、草稿过滤及禁止降级", UpdateChecks.Versions);
        Test("安装与更新：微信专用标记、安装中保护及兼容握手", () => UpdateChecks.Edition(root));
        Test("检查更新：受限重定向、断网、取消和下载长度异常", UpdateChecks.Download);
        Test("检查更新：版本、校验值、路径、重复文件和夹带资料拦截", () => UpdateChecks.Package(root));
        Test("检查更新：话术、设置、回收站和附件可完整还原，缺附件停止", () => UpdateChecks.Backup(root));
        Test("保存附件后正确激活页签，转为文本后可搜索新内容", () => LayoutChecks.CheckSavedEntryNavigation(new LibraryStore(Path.Combine(root,"saved-entry-view")),root));
        Test("未绑定时双击仅展开贴靠设置，不填入也不发送", () => LayoutChecks.CheckFillWithoutTarget(new LibraryStore(Path.Combine(root,"fill-unbound-layout"))));
        Test("默认侧栏及选中预览布局不越界", () => { LayoutChecks.CheckMain(store,366,700,false); LayoutChecks.CheckMain(store,366,700,true,Path.Combine(root,"main-preview.png")); });
        Test("原版布局预览使用独立示例数据", () => {
            var fixture = new LibraryStore(Path.Combine(root, "layout-preview-demo"));
            var categoryNames = new[] { "欢迎语", "常见问题", "产品介绍", "操作手册", "报价说明", "活动案例", "安装设置", "售后支持", "节日活动" };
            var replies = new (string Title, string Text)[] {
                ("首次接待", "您好，我来帮您看一下。请问这次活动预计有多少人参加？"),
                ("收集需求", "方便说一下活动时间、参与人数，以及您希望实现的互动效果吗？"),
                ("产品介绍", "支持大屏互动、签到和线上会场，可以按活动场景搭配使用。"),
                ("试用入口", "可以先创建一场测试活动，把流程走一遍再确定正式版本。"),
                ("大屏签到", "现场来宾用手机扫码签到，大屏可以同步展示签到效果。"),
                ("互动抽奖", "可以提前配置奖品、参与范围和中奖规则，正式开始前建议先彩排。"),
                ("摇一摇游戏", "参与者扫码进入游戏，用手机摇动控制进度，大屏实时展示排名。"),
                ("云会场", "可将活动介绍、日程和互动入口放在同一个移动页面上。"),
                ("自助签到", "根据活动需要选择扫码或名单签到，便于现场快速核验。"),
                ("核对套餐", "我先按人数和功能帮您确认适合的版本，有需要再补充扩容。"),
                ("人数扩容", "请先核对目前的参与上限和预计人数，再计算需要的扩容数量。"),
                ("活动彩排", "建议提前用两台手机和一台大屏跑一遍，检查签到和互动流程。"),
                ("确认现场设备", "请确认现场网络、电脑和投影连接都正常，再打开正式活动页面。"),
                ("查看操作手册", "您可以按手册逐步设置；如果卡在哪一步，告诉我页面上的提示。"),
                ("排查扫码问题", "请检查活动是否开启，以及手机和大屏是否使用了同一场活动。"),
                ("售后跟进", "问题我已记下，核对后再回复您。感谢耐心等待。")
            };
            fixture.Change(data => {
                data.Categories.Clear();
                data.Entries.Clear();
                for (int i=0;i<categoryNames.Length;i++) data.Categories.Add(new Category { Id="sample-cat-"+i, Name=categoryNames[i] });
                for (int i=0;i<replies.Length;i++) data.Entries.Add(new Entry { Id="sample-reply-"+i, Title=replies[i].Title, Order=i,
                    CategoryId=data.Categories[i%categoryNames.Length].Id, Parts=new() { new ContentPart { Text=replies[i].Text } } });
            });
            LayoutChecks.CheckMain(fixture,390,844,false,Path.Combine(root,"native-reference-preview.png"));
        });
        Test("长正文的列表摘要保持完整表情，全文仍可搜索", () => {
            const string emoji = "👩🏽‍💻";
            var prefix = new string('字', 179);
            var entry = new Entry { Parts = new() { new ContentPart { Text = prefix + emoji + "\r\n唯一末尾词" } } };
            Assert(entry.ListSummary == prefix + "…");
            Assert(entry.Summary.EndsWith("唯一末尾词", StringComparison.Ordinal));
            var mixed = new Entry { Parts = new() { new ContentPart { Text = "你好🙂\n第二行" }, new ContentPart { Kind = "file", Name = "验收.txt" } } };
            Assert(mixed.ListSummary == mixed.Summary);
        });
        Test("大列表只生成可见附近的行，搜索命中完整正文并可清空恢复", () => {
            var fixture = new LibraryStore(Path.Combine(root, "large-list-layout"));
            var text = new string('字', 5_000);
            const string unique = "只有正文末尾才有的关键字";
            const int count = 300;
            fixture.Change(data => {
                data.Entries.Clear();
                for (int i = 0; i < count; i++)
                    data.Entries.Add(new Entry { Id = "test-" + i, Title = "大列表样本 " + i, Order = i, CategoryId = data.Categories[0].Id,
                        Parts = new() { new ContentPart { Text = i == count - 1 ? text + unique : text } } });
            });
            LayoutChecks.CheckLargeEntryList(fixture, count, unique, "test-" + (count - 1));
        });
        Test("自用话术菜单折叠资料工具且隐藏测试会话", () => SpeechSidebarChecks.Menu(root));
        Test("分组新增与顶部切换、窄窗口溢出、分组内分类管理", () => SpeechSidebarChecks.GroupNavigation(root));
        Test("二级话术缩进与收展、一级直属话术及字号行高", () => SpeechSidebarChecks.Hierarchy(root));
        Test("快捷分类与下拉筛选双向同步", () => LayoutChecks.CheckCategoryRail(new LibraryStore(Path.Combine(root, "category-rail"))));
        Test("窄侧栏与低窗口布局不越界", () => { LayoutChecks.CheckMain(store,316,560,true); });
        Test("150% 副屏预留窗口边框后的 500 DIP 客户区保持底部按钮可用", () => {
            var originalSize = store.Data.Settings.FontSize;
            try
            {
                foreach (double size in new[] { 13d, 20d })
                {
                    store.Change(d => d.Settings.FontSize = size);
                    LayoutChecks.CheckMain(store, 324, 500, true,
                        requiredButtons: new[] { "最小化到系统托盘", "设置", "选择窗口", "复制文字", "填入", "编辑", "新增一级分类", "管理" });
                }
            }
            finally { store.Change(d => d.Settings.FontSize = originalSize); }
        });
        Test("大字号布局不越界", () => { foreach (var size in new[] { 16d,18,20 }) { store.Change(d => d.Settings.FontSize = size); LayoutChecks.CheckMain(store,366,700,true); LayoutChecks.CheckMain(store,316,560,true); } store.Change(d => d.Settings.FontSize = 13); });
        Test("窗口跟随：三软件组合、切前台层级、主动隐藏与不抢焦点", DockInteractionChecks.Follow);
        Test("微信窗口：多语言主窗识别、图片预览和同名工具窗拦截", DockInteractionChecks.WeChatFrames);
        Test("微信吸附：同进程预览不夺位，关闭后回原主窗，原窗失效不锁死",DockInteractionChecks.StickyWeChatMain);
        Test("吸附总开关：图形、选择持久化、移除状态条",()=>DockInteractionChecks.Controls(root));
        Test("二级分类：真实 WPF 展开、双击标题填入合成草稿、失焦阻断",()=>DockInteractionChecks.Nested(root));
        Test("微信输入框：按下至光标恢复期间核对原窗口、位置、标题和时限",DraftFocusChecks.TimedProof);
        Test("微信快速双击：闪烁采样中交给侧栏只暂停，返回原会话重新复核",DraftFocusChecks.BlinkHandoff);
        Test("微信手动发送后：只从同一个新前台输入框观察光标，拒绝侧栏回窗和重用旧证据",DraftFocusChecks.ForegroundAfterSend);
        Test("微信图文：等待图片期间切出再切回、新点击、换焦点或取消均不能恢复派发",DraftFocusChecks.InterruptedMixed);
        Test("微信首次点击：仅按住原输入框至微信激活才重取凭证，原始时限不延长",()=>DraftFocusChecks.Activation(true));
        Test("微信首次点击：松开、遮挡、拖动、换窗、重绑、过期均拒绝",()=>DraftFocusChecks.Activation(false));
        Test("微信同一计时回合切到自身侧栏：只保留原 1 秒凭证，换窗不得写入",DraftFocusChecks.SameTickSidebarHandoff);
        Test("微信标题通过后输入归属尚未读取：同侧栏能保留旧凭证，实际归属拒绝不可恢复",DraftFocusChecks.NativeEditorObservationHandoff);
        Test("微信连续双击：只接受空白起点、唯一末尾光标及原草稿轮廓",DraftAppendChecks.Surface);
        Test("微信连续双击：只在两条已核对话术间补一个普通空格，保留原有空白",DraftAppendChecks.TextContinuation);
        Test("微信草稿末尾复核后续写：不更新原时限，不为编辑过或到期草稿加分隔",DraftAppendChecks.RetouchedTextContinuation);
        Test("微信连续双击：窄窗和宽窗使用完整输入带，最右侧有文字时仍阻断",DraftAppendChecks.ResizedBand);
        Test("微信连续双击：两次采样间短按仅匹配同一行松开时间，不延长草稿时限",DraftAppendChecks.FastRowRelease);
        Test("微信连续双击：重点击只可确认同一已生成文字末尾，不能恢复改动、切窗或超时",DraftAppendChecks.ExactTailRetouch);
        Test("微信连续双击：绑定、过期、焦点、选区、搜索、标题、异常和重复操作阻断",DraftAppendChecks.Guards);
        Test("微信连续双击：WPF 直属和二级分别接续，其他操作、单击、跨行不续填",()=>DraftAppendChecks.Rows(root));
        Test("微信双击：仅在原按下 850ms 内回原窗一次并实际复核光标",()=>DraftFocusChecks.SidebarBlink(true));
        Test("微信双击：待确认时切窗、期限、会话、搜索、位置或凭据变化均拒绝",()=>DraftFocusChecks.SidebarBlink(false));
#if DRAFT_QA_TRACE
        Test("微信诊断：限标记测试目录，拒绝日常目录和旧版，只记枚举、序号和相对时长",()=>DraftTrace.CheckIsolation(root));
#endif
        Test("微信双击：首次点按不提示失败，一次失焦仅一个结果",()=>DraftFocusChecks.Routed(root,false));
        Test("微信双击：合成延迟填入、去旧提示、不同话术、无重复反馈",()=>DraftFocusChecks.Routed(root,true));
        Test("微信双击复盘：就绪后的 359ms 首击失证；第二击不能借旧证或新证，完整重做才填入一次",()=>{
            DraftFocusChecks.Routed(root,true,false);
            DraftFocusChecks.Routed(root,true,true);
        });
        Test("单击箭头：合成文件传输助手及身份／空草稿／附件变更阻断",()=>DockInteractionChecks.SelfArrow(root));
        Test("单击箭头：合成两阶段填入、精确核对、单次提交与回执",()=>DockInteractionChecks.SelfArrowStages(root));
        Test("普通微信箭头验收：独立快捷键、同路预填、一次请求、编辑和焦点拦截",()=>DockInteractionChecks.OrdinaryArrow(root));
        Test("话术左箭头：独立点击区域、完整正文、仅发送所点行一次", () => QuickSendChecks.Arrow(root));
        Test("话术左箭头：列表和搜索悬停区分不可用与本地直发，不穿透、不误发", () => QuickSendChecks.Affordance(root));
        Test("微信左箭头：未经实测的目标不发送，也不冒充填入入口",()=>QuickSendChecks.WeChatDraftArrow(root));
        Test("话术左箭头：禁用、失焦、失效、附件、已有草稿及内容变化均拦截", QuickSendChecks.Guards);
        Test("直接发送：不吞尾部空行，不接收空内容；普通填入零发送", () => {
            var f = new DeliveryFixture { Replacement="测试回复\n" };
            Throws(() => f.Deliver());
            Assert(f.SendCount == 0 && f.Draft == "测试回复\n");
            var blocked = new DeliveryFixture { ClipboardText=" " };
            Throws(() => blocked.Deliver());
            Assert(blocked.PasteCount == 0 && blocked.SendCount == 0);
            var draft = new DeliveryFixture();
            Assert(draft.Deliver(false) && draft.Draft == draft.ClipboardText && draft.SendCount == 0);
        });
        Test("发送流程：空草稿只粘贴一次且只发送一次", () => { var f = new DeliveryFixture(); f.Deliver(); Assert(f.PasteCount == 1 && f.SendCount == 1 && f.Draft == ""); });
        Test("填入、发送或复制完成后，最近使用写入失败仍保留动作结果", () => {
            var library = new LibraryStore(Path.Combine(root, "used-at-save-failure"));
            var entry = library.Data.Entries[0];
            var oldUsedAt = entry.UsedAt;
            var original = File.ReadAllBytes(library.DataFile);
            using (var locked = new FileStream(library.DataFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                foreach (var send in new[] { false, true })
                {
                    var fixture = new DeliveryFixture { Draft = send ? "" : "之前的草稿" };
                    Assert(fixture.Deliver(send));
                    var outcome = send ? "已执行一次发送，请先在目标聊天核对结果，避免重复发送。" : "已填入并核对文字，请检查后手动发送。";
                    var status = MainWindow.RecordCompletedUse(library, entry.Id, outcome);
                    Assert(status == outcome + " 最近使用记录未保存。");
                    Assert(fixture.PasteCount == 1 && fixture.SendCount == (send ? 1 : 0));
                    Assert(fixture.Draft == (send ? "" : "之前的草稿" + fixture.ClipboardText));
                }

                var copies = 0;
                ClipboardAccess.Write(() => copies++).GetAwaiter().GetResult();
                Assert(MainWindow.RecordCompletedUse(library, entry.Id, "文字已复制，可以粘贴到聊天框。") ==
                    "文字已复制，可以粘贴到聊天框。 最近使用记录未保存。");
                Assert(copies == 1);
            }

            Assert(entry.UsedAt == oldUsedAt && library.Data.Entries[0].UsedAt == oldUsedAt);
            Assert(File.ReadAllBytes(library.DataFile).SequenceEqual(original));
            const string success = "文字已复制，可以粘贴到聊天框。";
            Assert(MainWindow.RecordCompletedUse(library, entry.Id, success) == success);
            Assert(new LibraryStore(library.Root).Data.Entries[0].UsedAt != oldUsedAt);
        });
        Test("微信不能确认输入框时明确报告未填入且未发送", () => {
            var hint = MainWindow.ComposerBlockedStatus("微信");
            Assert(hint.Contains("已贴靠微信") && hint.Contains("未填入、未发送") && hint.Contains("复制文字"));
        });
        Test("直接发送拒绝未经验证的微信、企微和钉钉窗口", () => {
            foreach (var name in new[] { "Weixin", "WXWork", "DingTalk" })
            {
                var target = new TargetWindow(IntPtr.Zero, 0, name, "测试窗口", DesktopLink.Label(name));
                Assert(!DesktopLink.CanDirectSend(target));
                Throws(() => DesktopLink.EnsureDirectSendAllowed(target));
            }
        });
        Test("同名普通窗口和失效窗口均不能直接发送", () => {
            var ordinary = new System.Windows.Window { Title = "本地测试会话 · 不会发送给任何人" };
            var handle = new System.Windows.Interop.WindowInteropHelper(ordinary).EnsureHandle();
            var target = new TargetWindow(handle, Environment.ProcessId, "ReplyMate", ordinary.Title, "本地测试窗口");
            try { Assert(!DesktopLink.CanDirectSend(target)); }
            finally { ordinary.Close(); }
            Assert(!DesktopLink.CanDirectSend(target));
        });
        Test("发送流程：已有草稿禁止直接发送且不修改草稿", () => { var f = new DeliveryFixture { Draft = "原草稿" }; Throws(() => f.Deliver()); Assert(f.PasteCount == 0 && f.SendCount == 0 && f.Draft == "原草稿"); });
        Test("发送流程：已有附件不填入，送出前出现附件不发送", () => {
            var existing = new DeliveryFixture { HasPendingAttachments = true };
            Throws(() => existing.Deliver());
            Assert(existing.PasteCount == 0 && existing.SendCount == 0 && existing.HasPendingAttachments);
            var added = new DeliveryFixture { OnRead = f => { if (f.ReadCount == 2) f.HasPendingAttachments = true; } };
            Throws(() => added.Deliver());
            Assert(added.PasteCount == 1 && added.SendCount == 0 && added.Draft == added.ClipboardText && added.HasPendingAttachments);
        });
        Test("填入流程：保留已有草稿且不按发送键", () => { var f = new DeliveryFixture { Draft = "原草稿" }; f.Deliver(false); Assert(f.PasteCount == 1 && f.SendCount == 0 && f.Draft == "原草稿测试回复"); });
        Test("填入与发送：切回目标后旧输入框失去焦点，保留剪贴板和草稿", () => {
            foreach (var send in new[] { false, true })
            {
                int prepared = 0;
                var fixture = new DeliveryFixture { Draft = "保留原草稿", OnActivate = f => f.Focused = false };
                fixture.PrepareClipboard = () => { prepared++; return System.Threading.Tasks.Task.CompletedTask; };
                Throws(() => fixture.Deliver(send));
                Assert(fixture.ActivationCount == 1 && prepared == 0 && fixture.ReadCount == 0);
                Assert(fixture.PasteCount == 0 && fixture.SendCount == 0 && fixture.Draft == "保留原草稿");
            }
        });
        Test("填入：剪贴板准备时同一窗口改去搜索框，不读旧草稿也不粘贴", () => {
            var fixture = new DeliveryFixture { Draft = "保留原草稿" };
            fixture.PrepareClipboard = () => { fixture.Focused = false; return System.Threading.Tasks.Task.CompletedTask; };
            Throws(() => fixture.Deliver(false));
            Assert(fixture.ActivationCount == 1 && fixture.ReadCount == 0 && fixture.PasteCount == 0 && fixture.Draft == "保留原草稿");
        });
        Test("填入准备期间切到其他软件时不抢回窗口也不粘贴", () => {
            foreach (var send in new[] { false, true })
            {
                var prepared = new System.Threading.Tasks.TaskCompletionSource();
                var f = new DeliveryFixture { PrepareClipboard = () => prepared.Task };
                var delivery = DeliveryWorkflow.Execute(f.Port(), f.ClipboardText, send);
                Assert(!delivery.IsCompleted && f.ActivationCount == 1);
                f.CanActivateTarget = false;
                f.Foreground = false;
                prepared.SetResult();
                Throws(() => delivery.GetAwaiter().GetResult());
                Assert(f.ActivationCount == 1 && f.PasteCount == 0 && f.SendCount == 0 && f.Draft == "");
            }
        });
        Test("填入开始时其他窗口已在前台则不改剪贴板", () => {
            var f = new DeliveryFixture { CanActivateTarget = false };
            var preparations = 0;
            f.PrepareClipboard = () => { preparations++; return System.Threading.Tasks.Task.CompletedTask; };
            Throws(() => f.Deliver(false));
            Assert(preparations == 0 && f.ActivationCount == 0 && f.PasteCount == 0 && f.SendCount == 0);
        });
        Test("填入流程：切回窗口时草稿更新，按最新草稿追加并核对", () => {
            var f = new DeliveryFixture { Draft = "切换前", OnActivate = x => x.Draft = "切换后草稿🙂\n" };
            Assert(f.Deliver(false));
            Assert(f.Draft == "切换后草稿🙂\n测试回复" && f.PasteCount == 1 && f.SendCount == 0);
        });
        Test("发送流程：切回窗口时出现新草稿，不粘贴也不发送", () => {
            var f = new DeliveryFixture { OnActivate = x => x.Draft = "刚恢复的草稿" };
            Throws(() => f.Deliver());
            Assert(f.Draft == "刚恢复的草稿" && f.PasteCount == 0 && f.SendCount == 0);
        });
        Test("填入结果：空草稿与多行追加通过内容核对", () => { foreach (var draft in new[] { "", "原草稿", "第一行\n第二行\n" }) { var f = new DeliveryFixture { Draft = draft, ClipboardText = "您好🙂\nhttps://example.com" }; Assert(f.Deliver(false)); Assert(f.Draft == draft + f.ClipboardText && f.PasteCount == 1 && f.SendCount == 0); } });
        Test("填入结果：拒绝输入或缺字不能报告成功", () => { foreach (var f in new[] { new DeliveryFixture { RejectPaste = true }, new DeliveryFixture { Replacement = "只有半段" } }) { Throws(() => f.Deliver(false)); Assert(f.PasteCount == 1 && f.SendCount == 0); } });
        Test("填入结果：原草稿被替换时提示不一致且不重试", () => { var f = new DeliveryFixture { Draft = "原草稿", OnRead = x => { if (x.ReadCount == 2) x.Draft = x.ClipboardText; } }; Throws(() => f.Deliver(false)); Assert(f.PasteCount == 1 && f.SendCount == 0); });
        Test("填入结果：读取能力缺失只能报告未核对", () => { var f = new DeliveryFixture { Readable = false }; Assert(!f.Deliver(false)); Assert(f.PasteCount == 1 && f.SendCount == 0); var lost = new DeliveryFixture { OnRead = x => { if (x.ReadCount == 2) x.Readable = false; } }; Assert(!lost.Deliver(false)); Assert(lost.PasteCount == 1 && lost.SendCount == 0); });
        Test("填入结果：文件粘贴不冒充已确认接收", () => { var f = new DeliveryFixture(); Assert(!DeliveryWorkflow.Execute(f.Port(),null,false).GetAwaiter().GetResult()); Assert(f.PasteCount == 1 && f.SendCount == 0); });
        Test("附件填入：准备后剪贴板被改写或无法核对时零粘贴", () => {
            foreach (uint current in new uint[] { 0, 19, 20 })
            {
                uint sequence = 0;
                var f = new DeliveryFixture { Draft = "保留原草稿" };
                f.PrepareClipboard = () => { sequence = 19; return System.Threading.Tasks.Task.CompletedTask; };
                f.OnFocusCheck = x => { if (x.FocusChecks == 2) sequence = current; };
                f.VerifyClipboard = () => DeliveryChecks.EnsureClipboardUnchanged(19, sequence);
                void Fill() => DeliveryWorkflow.Execute(f.Port(), null, false).GetAwaiter().GetResult();
                if (current == 19) Fill(); else Throws(Fill);
                Assert(f.PasteCount == (current == 19 ? 1 : 0) && f.SendCount == 0);
                if (current != 19) Assert(f.Draft == "保留原草稿");
            }
            Throws(() => DeliveryChecks.EnsureClipboardUnchanged(0, 0));
        });
        Test("填入流程：读取原草稿时切换窗口则不输入", () => { var f = new DeliveryFixture { OnRead = x => x.Foreground = false }; Throws(() => f.Deliver(false)); Assert(f.PasteCount == 0 && f.SendCount == 0); });
        Test("文字粘贴：完整中文、表情和换行载荷通过核对", () => { const string text = "【验收】第一行\n第二行🙂\nhttps://example.com\n结束。"; DeliveryChecks.EnsureClipboardText(text,text); });
        Test("文字粘贴：剪贴板被替换、丢失或换行改变时拒绝", () => { const string text = "第一行\n第二行🙂"; foreach (var actual in new string?[] { null, "", "其他内容", "第一行 第二行🙂", "🙂第一行\n第二行" }) Throws(() => DeliveryChecks.EnsureClipboardText(text,actual)); });
        Test("发送流程：目标关闭、焦点错误时不粘贴", () => { foreach (var f in new[] { new DeliveryFixture { Available = false }, new DeliveryFixture { Focused = false }, new DeliveryFixture { Foreground = false } }) { Throws(() => f.Deliver()); Assert(f.PasteCount == 0 && f.SendCount == 0); } });
        Test("发送流程：粘贴被拒绝或内容不完整时不发送", () => { foreach (var f in new[] { new DeliveryFixture { RejectPaste = true }, new DeliveryFixture { Replacement = "只有半段" } }) { Throws(() => f.Deliver()); Assert(f.PasteCount == 1 && f.SendCount == 0); } });
        Test("发送流程：无法读取草稿时不操作", () => { var f = new DeliveryFixture { Readable = false }; Throws(() => f.Deliver()); Assert(f.PasteCount == 0 && f.SendCount == 0); });
        Test("发送流程：读取粘贴内容期间切换窗口时不发送", () => { var f = new DeliveryFixture { OnRead = x => { if (x.ReadCount == 2) x.Foreground = false; } }; Throws(() => f.Deliver()); Assert(f.PasteCount == 1 && f.SendCount == 0); });
        Test("发送流程：末次焦点查询期间窗口关闭时不发送", () => { var f = new DeliveryFixture { OnFocusCheck = x => { if (x.PasteCount > 0) x.Available = false; } }; Throws(() => f.Deliver()); Assert(f.PasteCount == 1 && f.SendCount == 0); });
        Test("剪贴板短暂占用后自动重试成功", () => { int calls = 0; ClipboardAccess.Write(() => { calls++; if (calls<4) throw new System.Runtime.InteropServices.COMException("busy",unchecked((int)0x800401D0)); },_ => System.Threading.Tasks.Task.CompletedTask).GetAwaiter().GetResult(); Assert(calls == 4); });
        Test("剪贴板持续占用有限重试并保留错误", () => { int calls = 0; Throws(() => ClipboardAccess.Write(() => { calls++; throw new System.Runtime.InteropServices.COMException("busy",unchecked((int)0x800401D0)); },_ => System.Threading.Tasks.Task.CompletedTask).GetAwaiter().GetResult()); Assert(calls == 8); });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
        Test("微信预览仅允许明确的纯文字填入，不接受附件或直接发送", () => {
            var sample = new Entry { Title = "验收", Parts = new() {
                new ContentPart { Text = "普通话术🙂第一行" }, new ContentPart { Text = "第二行" }
            } };
            Assert(WeChatQaSamples.PreviewDraft("fill",sample) == sample.PlainText);
            Assert(WeChatQaSamples.PreviewDraft("copy",sample) == null);
            Assert(WeChatQaSamples.PreviewDraft("send",sample) == null);
            Assert(WeChatQaSamples.DoubleClickDraft("fill",sample) == null);
            sample.Parts.Add(new ContentPart { Kind = "image", Name = "sample.png" });
            Assert(WeChatQaSamples.PreviewDraft("fill",sample) == null);
            sample.Parts.RemoveAt(2); sample.DeletedAt = DateTime.Now;
            Assert(WeChatQaSamples.PreviewDraft("fill",sample) == null);
        });
        Test("微信预览普通文字保留换行，拒绝空白和非正文控制字符", () => {
            Assert(WeChatQaSamples.CanUsePreviewText("验收🙂\r\n第二行\t完成"));
            Assert(!WeChatQaSamples.CanUsePreviewText(" "));
            Assert(!WeChatQaSamples.CanUsePreviewText(new string('x', 5001)));
            Assert(!WeChatQaSamples.CanUsePreviewText("提示\u202e反向"));
            Assert(!WeChatQaSamples.CanUsePreviewText("测试\u0000正文"));
        });
        Test("微信 A→B→A：搜索或会话标题变化立即撤销旧证据",DraftFocusChecks.ChangedChat);
        Test("微信切会话：拖宽会话列表，同一实测输入框用于双击和左箭头",DraftFocusChecks.MovedComposerSeam);
        Test("微信左箭头：侧栏重读标题、活动聊天重验输入框，阻断失焦和重复发送",DraftFocusChecks.ArrowPanelReproof);
        Test("微信重开：同 HWND 恢复和新 HWND 重连都不复用旧手势",DockInteractionChecks.ReopenedWeChatFrame);
        Test("微信重开首个双击：同主窗 Qt 空框焦点一次性请求，必须重新看见光标",DraftFocusChecks.ReopenedIdleQtGesture);
        Test("微信切会话首击：普通窗口按实时边框定位空白输入区，不依赖旧坐标",()=>DraftFocusChecks.IdleComposer(true));
        Test("微信切会话首击：已有内容、可用发送键、歧义和缺失边框不触发聚焦",()=>DraftFocusChecks.IdleComposer(false));
        Test("微信切会话首击：侧栏先激活时只认同一会话的新鲜证据，切回后等待真实光标",DraftFocusChecks.IdleSidebarReturn);
        Test("微信手动发送后：置为第一行的绿色会话不等于搜索，实际搜索仍阻断填入",DraftFocusChecks.FirstConversationIsNotSearch);
        Test("微信连续左箭头：长单段使用单一文字包，尾行呈现稳定且仍有光标才可发送",DraftFocusChecks.LongArrowText);
        Test("微信侧栏先激活：不依赖旧光标或轮询，认鲜活标题并在真正返回后重验",DraftFocusChecks.PanelFirstGesture);
        Test("微信图文：已测框与变宽编辑区的末端光标可识别，多个光标不输入",DraftFocusChecks.ResizedCaret);
        Test("微信左箭头：只允许新鲜的本侧栏交回，原窗口、输入框和光标必须重验",DraftFocusChecks.OwnPanelArrowWitness);
        Test("微信左箭头：重新回到原框的可恢复纯文字容许两次闪烁，不延长不透明内容许可",PreviewClipboardChecks.ReacquiredCaretBudget);
        Test("微信回窗：系统受理后空前台、78ms 调度延迟及重复采样不误拒",()=>DraftFocusChecks.TransientZero(true));
        Test("微信回窗：200ms 总截止不补轮询，切窗、被拒、过期不放行",()=>DraftFocusChecks.TransientZero(false));
        Test("微信侧栏只请求一次返回，等待异步前台切换", () => {
            IntPtr sidebar = (IntPtr)12, chat = (IntPtr)23, foreground = sidebar;
            int requests = 0, waits = 0;
            var ok = WeChatDraftQa.ReturnFromSidebar(sidebar, chat, () => true, () => foreground,
                hwnd => { Assert(hwnd == chat); requests++; return true; },
                ms => { Assert(ms == 20); if (++waits == 3) foreground = chat; return System.Threading.Tasks.Task.CompletedTask; });
            Assert(ok.GetAwaiter().GetResult() && requests == 1 && waits == 3);
        });
        Test("微信侧栏切窗中若跳到其他应用、凭据过期或未完成切换则停止", () => {
            IntPtr sidebar = (IntPtr)12, chat = (IntPtr)23, other = (IntPtr)34;
            foreach (var reason in new[] { "before", "during", "expired", "timeout" })
            {
                IntPtr foreground = reason == "before" ? other : sidebar;
                int requests = 0, waits = 0;
                var ok = WeChatDraftQa.ReturnFromSidebar(sidebar, chat,
                    () => reason != "expired" || waits == 0, () => foreground, hwnd => { requests++; return true; },
                    ms => {
                        waits++;
                        if (reason == "during") foreground = other;
                        if (reason == "expired") foreground = chat;
                        return System.Threading.Tasks.Task.CompletedTask;
                    });
                Assert(!ok.GetAwaiter().GetResult());
                Assert(requests == (reason == "before" ? 0 : 1));
                Assert(waits == (reason == "before" ? 0 : reason == "timeout" ? 10 : 1));
            }
        });
        PreviewClipboardChecks.Run(Test);
        Test("Media clipboard observers: ordered dispatch metadata for pure image and mixed rows",MediaPasteChecks.Order);
        Test("Media arrow: complete ordered fill issues one request; partial, duplicate or focus loss issues none",MediaPasteChecks.ArrowSubmit);
        Test("Media clipboard observers: final acknowledgement cannot override an interrupted/uncertain transfer",MediaPasteChecks.Refusals);
        Test("Media clipboard observers: one PDF packet without changing blank-composer or file protections",()=>MediaPasteChecks.Pdf(Path.Combine(root,"media-pdf-observer")));
        Test("PDF file guard: the exact named staged file remains open and rejects normal writes or moves",()=>PdfDraftSubmissionChecks.Lease(Path.Combine(root,"pdf-send-file-lease")));
        Test("PDF file guard: one dispatch plus terminal success and uninterrupted editor, no replay",()=>PdfDraftSubmissionChecks.Guard(Path.Combine(root,"pdf-send-terminal")));
        Test("右键纯文字显式复制：只生成可完整进出剪贴板的标准 Unicode 文本",PreviewClipboardChecks.OwnPureTextCopy);
        Test("右键纯文字显式复制：保留更新内容，写入前预分配，失败不会再次清空",PreviewClipboardChecks.OwnPureTextCopyGuard);
        Test("微信非文字剪贴板：单行中文保留空格，等光标后只操作一次", () => {
            int waits = 0, count = 0;
            const string line = " 【验收】原样填入 ABC，完成！ ";
            var result = WeChatQaClipboard.TypeWithRichClipboard(line, () => true,
                () => waits == 2, () => false, sent => { Assert(sent == line); count++; return (uint)sent.Length * 2; },
                _ => { waits++; return System.Threading.Tasks.Task.CompletedTask; });
            Assert(result.GetAwaiter().GetResult() == null && waits == 2 && count == 1);
        });
        Test("微信非文字剪贴板：不输入回车、换行、制表符、代理对或控制符", () => {
            foreach (string? line in new[] { null, "", " ", "a\r", "a\n", "a\t", "a🙂", "a\ud83d", "a\u0000", "a\u001b", "a\u2028", "a\u202e", "a\u2069", new string('x',5001) })
            {
                Assert(!WeChatQaClipboard.CanTypePreviewLine(line));
                var result = WeChatQaClipboard.TypeWithRichClipboard(line, () => true, () => true, () => false,
                    sent => throw new Exception("不得输入"), _ => System.Threading.Tasks.Task.CompletedTask);
                Assert(result.GetAwaiter().GetResult() != null);
            }
        });
        Test("微信非文字剪贴板：焦点或剪贴板变化、组合键按下、无光标均不输入", () => {
            foreach (var reason in new[] { "before", "just-before", "modifier", "caret" })
            {
                int checks = 0, waits = 0;
                var result = WeChatQaClipboard.TypeWithRichClipboard("验证", () => reason != "before" &&
                    (reason != "just-before" || ++checks < 2), () => reason != "caret", () => reason == "modifier",
                    sent => throw new Exception("不得输入"),
                    _ => { waits++; return System.Threading.Tasks.Task.CompletedTask; });
                Assert(result.GetAwaiter().GetResult() != null && waits == (reason == "caret" ? 14 : 0));
            }
        });
        Test("微信非文字剪贴板：系统拒绝或部分接受绝不二次补发", () => {
            foreach (uint accepted in new uint[] { 0, 3 })
            {
                int calls = 0;
                var result = WeChatQaClipboard.TypeWithRichClipboard("验证", () => true, () => true, () => false,
                    sent => { calls++; return accepted; }, _ => System.Threading.Tasks.Task.CompletedTask);
                var issue = result.GetAwaiter().GetResult();
                Assert(calls == 1 && issue != null && (issue == WeChatQaClipboard.PartialInput) == (accepted == 3));
            }
        });
        Test("微信仅启用量过的输入框尺寸，陌生布局不填入", () => {
            Assert(WeChatDraftQa.PersonalComposerOffset(806,836,false) == 0);
            Assert(WeChatDraftQa.PersonalComposerOffset(778,912,true) == 84);
            Assert(WeChatDraftQa.PersonalComposerOffset(778,912,false) == null);
            Assert(WeChatDraftQa.PersonalComposerOffset(792,944,true) == 109);
            int gray(int v)=>v<<16|v<<8|v;
            Assert(WeChatComposerLayout.UniqueEditorBorder(92,205,(_,y)=>gray(y==67 ? 220 : 246))==67);
            Assert(WeChatComposerLayout.UniqueEditorBorder(92,205,(_,y)=>gray(y is 67 or 89 ? 220 : 246))==null);
            Assert(WeChatComposerLayout.UniqueEditorBorder(92,205,(x,y)=>gray(y==67 && x<22 ? 220 : 246))==null);
            Assert(WeChatDraftQa.PersonalComposerOffset(792,944,false) == null);
            Assert(WeChatDraftQa.PersonalComposerOffset(792,946,true) == null);
            Assert(WeChatDraftQa.PointerInPersonalComposer(340,710,792,944,109));
            Assert(!WeChatDraftQa.PointerInPersonalComposer(340,650,792,944,109));
            Assert(WeChatDraftQa.PersonalComposerOffset(1920,1080,true) == null);
        });
        File.WriteAllText(report,JsonSerializer.Serialize(new { executedAt = DateTimeOffset.Now, root, passed = results.Count - failed, failed, results },LibraryStore.Json));
        return failed == 0 ? 0 : 1;
    }

    sealed class InterruptedAssetStream : MemoryStream
    {
        public override void CopyTo(Stream destination, int bufferSize)
        {
            destination.WriteByte(123);
            throw new IOException("模拟附件读取中断");
        }
    }

    static void WriteXlsxFixture(string path, string sheetTarget = "worksheets/list.xml", string targetMode = "Internal")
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
