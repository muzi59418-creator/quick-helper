using ReplyMate;
using System.IO.Compression;
using System.Text;

var work = Directory.CreateTempSubdirectory("replymate-cloud-smoke-");
int passed = 0, failed = 0;
void Try(string label, Action test)
{
    try { test(); passed++; Console.WriteLine($"PASS  {label}"); }
    catch (Exception ex) { failed++; Console.Error.WriteLine($"FAIL  {label}: {ex.Message}"); }
}
static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
string In(string name) => Path.Combine(work.FullName, name);
LibraryStore Store(string name) => new(In(name));

try
{
    Try("主题设置：旧资料、未知值回到森林精灵；紫藤花语可保存并切回", () =>
    {
        var older = System.Text.Json.JsonSerializer.Deserialize<Preferences>("{}");
        Need(older?.Theme == Preferences.ForestTheme, "旧资料默认主题发生变化");
        Need(Preferences.NormalizeTheme(null) == Preferences.ForestTheme, "空主题没有回到森林精灵");
        var store = Store("theme-synthetic");
        Need(store.Data.Settings.Theme == Preferences.SakuraTheme, "新资料库未使用樱花物语");
        Need(Preferences.Themes.Count==8, "插画主题数量有误");
        foreach (var (oldId,newId) in new[] { ("sakura-clay","cherry-story"), ("green","forest-sprite"),
            ("matcha-window","forest-sprite"), ("clay-glass","wisteria"), ("retro-radio","afternoon") })
        {
            store.Change(data=>data.Settings.Theme=oldId);
            Need(Store("theme-synthetic").Data.Settings.Theme==newId, "旧主题未迁移：" + oldId);
        }
        foreach (var option in Preferences.Themes)
        {
            store.Change(data => data.Settings.Theme = option.Id);
            Need(Store("theme-synthetic").Data.Settings.Theme == option.Id, "重开后主题丢失：" + option.Name);
        }
        store.Change(data => data.Settings.Theme = Preferences.WisteriaTheme);
        Need(Store("theme-synthetic").Data.Settings.Theme == Preferences.WisteriaTheme, "重开未保留紫藤花语");
        store.Change(data => data.Settings.Theme = "future");
        Need(Store("theme-synthetic").Data.Settings.Theme == Preferences.ForestTheme, "未知主题未回落");
        store.Change(data => data.Settings.Theme = Preferences.WisteriaTheme);
        store.Change(data => data.Settings.Theme = Preferences.ForestTheme);
        Need(Store("theme-synthetic").Data.Settings.Theme == Preferences.ForestTheme, "重开未保留绿主题");
    });
    Try("微信未识别输入框只允许复制；未绑定、企微、直接发送不得回落", () =>
    {
        Need(DraftCompatibility.For("微信", false) == DraftRoute.CopyOnly, "微信没有进入复制模式");
        Need(DraftCompatibility.For("微信", true) == DraftRoute.VerifiedComposer, "识别到的输入框未保留原流程");
        foreach (var app in new[] { null, "", "企业微信", "钉钉", "其他窗口" })
            Need(DraftCompatibility.For(app, false) == DraftRoute.Blocked, "未知或未验证目标错误进入复制模式");
        Need(DraftCompatibility.For("微信", false, true) == DraftRoute.Blocked, "发送请求不应进入兼容模式");
        foreach (var kind in new[] { "text", "image", "file" })
            Need(DraftCompatibility.CopiedStatus(kind).Contains("未发送"), "不能把复制标记为已发送");
    });
    Try("微信双击：仅填入模式可取双击行正文，复制、预览、附件与非测试内容不触发", () =>
    {
        var a = new Entry { Id = WeChatQaSamples.FirstId, Parts = new() { new() { Text = WeChatQaSamples.FirstText } } };
        var b = new Entry { Id = WeChatQaSamples.SecondId, Parts = new() { new() { Text = WeChatQaSamples.SecondText } } };
        Need(WeChatQaSamples.DoubleClickDraft("fill", a) == WeChatQaSamples.FirstText, "A 没有取 A 的正文");
        Need(WeChatQaSamples.DoubleClickDraft("fill", b) == WeChatQaSamples.SecondText, "B 没有取 B 的正文");
        foreach (var mode in new[] { "copy", "preview", "send" })
            Need(WeChatQaSamples.DoubleClickDraft(mode, a) == null, "非填入模式触发草稿");
        Need(WeChatQaSamples.DoubleClickDraft("fill", null) == null, "空白行触发草稿");
        a.Parts[0].Kind = "file";
        Need(WeChatQaSamples.DoubleClickDraft("fill", a) == null, "附件触发纯文字草稿");
        b.Parts[0].Text = "非验收内容";
        Need(WeChatQaSamples.DoubleClickDraft("fill", b) == null && !WeChatQaSamples.CanType(b.Parts[0].Text), "未授权内容触发草稿");
        b.Parts[0].Text = "【测试草稿】现场编辑的一条新话术🙂";
        Need(WeChatQaSamples.DoubleClickDraft("fill", b) == b.Parts[0].Text, "修改正文后不能只认固定样例");
        var newEntry = new Entry { Parts = new() { new() { Text = b.Parts[0].Text } } };
        Need(WeChatQaSamples.DoubleClickDraft("fill", newEntry) == b.Parts[0].Text, "新增测试话术应使用自己的正文");
        Need(WeChatQaSamples.CanType("【测试草稿】第一行🙂\r\n第二行") &&
            !WeChatQaSamples.CanType("【测试草稿】第一行\0第二行") &&
            !WeChatQaSamples.CanType("【测试草稿】" + new string('字', 205)), "换行应保留，拒绝 NUL 和超长文本");
    });
    Try("微信双击鼠标手势：同一行连点才填入，换行、切窗与连点不重复触发", () =>
    {
        var g = new WeChatQaGesture();
        Need(!g.Observe("A",1) && g.Observe("A",2) && !g.Observe("A",3), "同一行应只填一次");
        Need(!g.Observe("A",1) && !g.Observe("B",2), "换行不应填入");
        Need(!g.Observe("B",1), "单击不应填入");
        g.Reset();
        Need(!g.Observe("B",2), "切窗后不应延用之前的点击");
        Need(!g.Observe("B",1) && g.Observe("B",2), "另一个条目同样可填入");
    });
    Try("微信测试版失焦恢复：只认本程序侧栏和刚刚确认的输入框", () =>
    {
        Need(WeChatQaSamples.CanReturnToBoundEditor(true,100,800), "已知侧栏且凭据新鲜应可复核");
        Need(!WeChatQaSamples.CanReturnToBoundEditor(false,100,800), "外部窗口不允许抢回焦点");
        Need(!WeChatQaSamples.CanReturnToBoundEditor(true,100,1101), "过期不允许");
        Need(!WeChatQaSamples.CanReturnToBoundEditor(true,-1,200), "空凭据不允许");
        Need(!WeChatQaSamples.CanReturnToBoundEditor(true,500,100), "时序异常不允许");
    });
    Try("微信已确认会话可重复使用，但每次写入都需要新光标", () =>
    {
        Need(WeChatQaSamples.VerifiedSessionIsCurrent(100, 91_000), "一分钟后的同一会话无需重复确认");
        Need(!WeChatQaSamples.VerifiedSessionIsCurrent(100, 100 + WeChatQaSamples.VerifiedSessionMs), "应阻止过期会话");
        Need(!WeChatQaSamples.VerifiedSessionIsCurrent(-1, 100) && !WeChatQaSamples.VerifiedSessionIsCurrent(500, 100), "无确认或错误时序不能放行");
        Need(!WeChatQaSamples.CanReturnToBoundEditor(true, 100, 91_000), "会话仍有效不等于旧光标可以复用");
    });
    Try("企微原生光标：仅约定测试窗口和消息输入区可作为证据", () =>
    {
        Need(WeChatQaSamples.WeComLayoutSupported(1130,930), "支持当前已测窗口");
        Need(!WeChatQaSamples.WeComLayoutSupported(800,600), "拒绝未测布局");
        Need(WeChatQaSamples.WeComComposerCaret(438,713,1,19), "聊天框光标未通过");
        Need(!WeChatQaSamples.WeComComposerCaret(212,27,1,19), "不可把搜索框当聊天框");
        Need(!WeChatQaSamples.WeComComposerCaret(438,690,1,19), "不可把工具栏当聊天框");
        Need(!WeChatQaSamples.WeComComposerCaret(438,713,100,19), "非光标不能作为证据");
        Need(WeChatQaSamples.FreshWeComClick(100,300), "点击应能等候原生焦点切换");
        Need(!WeChatQaSamples.FreshWeComClick(100,900) && !WeChatQaSamples.FreshWeComClick(-1,100), "不可沿用旧的点击");
    });
    Try("钉钉草稿仅认本次输入框点击，搜索、换焦点与重复触发均拦截", () =>
    {
        var i = new DraftClickIntent();
        i.Observe(200,40,100);
        Need(!i.Confirm(400,700,900,875,150) && !i.Consume(160), "搜索框点击不能填入");
        i.Observe(500,735,200);
        Need(i.Confirm(400,700,900,875,400) && i.Consume(500) && !i.Consume(501), "一次点击只能填一次");
        i.Observe(500,735,200);
        Need(i.Confirm(400,700,900,875,400), "输入框点按有效");
        i.Clear();
        Need(!i.Consume(450), "切窗立即撤销凭据");
        i.Observe(500,735,200);
        Need(!i.Confirm(400,700,900,875,2800), "不应事后认可旧指针");
    });
    Try("CSV 预览不写入；导入保留中文、换行和表情", () =>
    {
        var s = Store("csv");
        string initial = File.ReadAllText(s.DataFile);
        string body = "  第一行🙂\n第二行  ";
        var preview = CsvTransfer.Preview($"标题,正文,分类,标签\n云测,\"{body}\",合成,测试", s);
        Need(preview.Rows.Single().Body == body && File.ReadAllText(s.DataFile) == initial, "预览影响了正文或源文件");
        CsvTransfer.Import(preview, s);
        Need(new LibraryStore(s.Root).Data.Entries.Single(e => e.Title == "云测").PlainText == body, "重新打开后正文不一致");
    });
    Try("标题高亮保存、备份后保留，旧资料与未知颜色安全回落", () =>
    {
        var lib = Store("title-highlight");
        var draft = new Entry { Title = "样本", TitleColor = "blue", CategoryId = lib.Data.Categories[0].Id,
            Parts = new() { new ContentPart { Text = "原正文" } } };
        var saved = lib.SaveEntry(draft, Array.Empty<Category>(), null);
        var read = new LibraryStore(lib.Root).Data.Entries.Single(e => e.Id == saved.Id);
        // The editor now saves rainbow blue (#168BF8). Legacy detail views halve its sRGB channels.
        Need(read.TitleColor == "blue" && ReplyTitleColors.BackgroundHex(read.TitleColor) == "#168BF8" &&
            read.TitleForeground == "#0B457C" && read.PlainText == "原正文","重开数据有误");
        var backup = In("title-highlight.zip"); lib.Backup(backup);
        var restored = Store("title-highlight-restore"); restored.Restore(backup);
        Need(restored.Data.Entries.Single(e => e.Id == saved.Id).TitleColor == "blue","恢复未保留标题颜色");
        draft.TitleColor = "invalid"; Need(lib.SaveEntry(draft, Array.Empty<Category>(), null).TitleColor == null,"无效颜色未回落");
        Need(new Entry().TitleForeground == "#BD5506","旧资料的默认颜色变了");
    });
    Try("紧凑列表只折叠预览换行，原话术不改变", () =>
    {
        const string body = "第一行\r\n第二行🙂";
        var entry = new Entry { Parts = new() { new ContentPart { Text = body } } };
        Need(!entry.ListSummary.Contains('\r') && !entry.ListSummary.Contains('\n') && entry.ListSummary.EndsWith("第二行🙂") && entry.PlainText == body, "紧凑摘要改动了原话术或没有折叠换行");
    });
    Try("Excel 首张可见表保留行号、富文本和公式缓存", () =>
    {
        string path = In("sample.xlsx");
        WorkbookFixture.WriteXlsxFixture(path);
        var sheet = XlsxTextTransfer.ReadFirstVisibleSheet(path);
        Need(sheet.Name == "话术整理" && sheet.RowNumbers.SequenceEqual(new[] { 2, 3, 5, 7, 9, 12 }), "工作表或源行号不一致");
        Need(sheet.Rows[1][2] == "  第一行🙂\n第二行  " && sheet.Rows[2][2] == "缓存文字_x000D_", "富文本或公式缓存不一致");
    });
    Try("附件副本保留原文件名和字节", () =>
    {
        var s = Store("attachments");
        const string name = "测试附件（样本）.txt";
        string path = In(name);
        byte[] payload = Encoding.UTF8.GetBytes("这是合成测试附件🙂");
        File.WriteAllBytes(path, payload);
        var part = s.ImportAsset(path, "file");
        string copy = s.TransferAssetPath(part);
        Need(Path.GetFileName(copy) == name && File.ReadAllBytes(copy).SequenceEqual(payload), "附件文件名或内容不一致");
        Need(copy != s.AssetPath(part), "传递副本不应是源附件");
    });
    Try("完整备份在独立资料库恢复；传递缓存不写入备份", () =>
    {
        var s = Store("backup-origin");
        string path = In("backup-fixture.txt");
        File.WriteAllText(path, "合成备份🙂");
        var part = s.ImportAsset(path, "file");
        s.Change(d => d.Entries[0].Parts.Add(part));
        s.TransferAssetPath(part);
        string backup = s.Backup(In("normal.zip"));
        using (var zip = ZipFile.OpenRead(backup))
            Need(zip.Entries.All(e => !e.FullName.Contains("transfer-cache", StringComparison.Ordinal)), "备份中包含临时传递副本");
        var dest = Store("restore-destination");
        dest.Restore(backup);
        var reopened = new LibraryStore(dest.Root);
        var restored = reopened.Data.Entries[0].Parts.Single(p => p.Kind == "file");
        Need(restored.Name == part.Name && restored.Asset != part.Asset, "恢复未正确重新分配附件键或保留原名");
        Need(File.ReadAllText(reopened.AssetPath(restored)) == "合成备份🙂", "恢复后附件不一致");
    });
    Try("同长度损坏附件被拒绝，原资料库保持不变", () =>
    {
        var s = Store("corrupt-source");
        const string payload = "Synthetic payload 12f118q7!";
        string path = In("corrupt-fixture.txt");
        File.WriteAllText(path, payload);
        var part = s.ImportAsset(path, "file");
        s.Change(d => d.Entries[0].Parts.Add(part));
        string sourceBackup = s.Backup(In("corrupt-origin.zip"));
        string tampered = In("tampered.zip");
        using (var input = ZipFile.OpenRead(sourceBackup))
        using (var output = ZipFile.Open(tampered, ZipArchiveMode.Create))
        {
            foreach (var original in input.Entries)
            {
                using var inputStream = original.Open();
                using var outputStream = output.CreateEntry(original.FullName, CompressionLevel.NoCompression).Open();
                inputStream.CopyTo(outputStream);
            }
        }
        var bytes = File.ReadAllBytes(tampered);
        int offset = bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(payload));
        Need(offset >= 0, "找不到合成附件字节");
        bytes[offset] ^= 1;
        File.WriteAllBytes(tampered, bytes);
        var dest = Store("corrupt-destination");
        string before = File.ReadAllText(dest.DataFile);
        try { dest.Restore(tampered); throw new InvalidOperationException("损坏附件未被拒绝"); }
        catch (InvalidDataException) { }
        Need(File.ReadAllText(dest.DataFile) == before && !Directory.EnumerateFiles(dest.Assets).Any(), "损坏备份改变了目标库");
    });
}
finally { work.Delete(recursive: true); }

Console.WriteLine($"云端逻辑检查：{passed} 通过，{failed} 失败。未运行 Windows 界面。");
return failed == 0 ? 0 : 1;
