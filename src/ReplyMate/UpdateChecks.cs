using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ReplyMate;

// Offline fixtures only. No settings, messages, running installations or external downloads are used.
internal static class UpdateChecks
{
    static void Require(bool result)
    {
        if (!result) throw new InvalidOperationException("更新校验未通过。");
    }

    static void Refuse(Action test)
    {
        try { test(); }
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or OperationCanceledException or FileNotFoundException)
        { return; }
        throw new InvalidOperationException("不安全的更新未被拒绝。");
    }

    sealed class Fake(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request.RequestUri!));
        }
    }

    static HelperRelease Release(string version) => new(HelperVersion.Parse(version),"离线更新说明",3,new string('a',64));
    static object Published(HelperRelease release, bool draft = false) => new {
        tag_name = "v" + release.Version, draft, prerelease = release.Version.Preview != null, body = release.Notes,
        assets = new[] { new { name = release.Package + ".zip", state = "uploaded", size = release.Size,
            browser_download_url = release.Url, digest = release.Sha256 == null ? null : "sha256:" + release.Sha256 } }
    };

    internal static void Versions()
    {
        var local = HelperVersion.Parse("0.2.6-preview.9");
        var newer = Release("0.2.6-preview.10");
        var older = Release("0.2.6-preview.4");
        var stable = Release("0.2.5");
        string json = JsonSerializer.Serialize(new[] {Published(older),Published(newer),Published(Release("1.0.0"),true),Published(stable)});
        using var feed = new UpdateFeed(new Fake(url => {
            Require(url.AbsoluteUri == "https://api.github.com/repos/muzi59418-creator/quick-helper/releases?per_page=100&page=1");
            return new HttpResponseMessage(HttpStatusCode.OK) {Content = new StringContent(json)};
        }));
        Require(feed.CheckAsync(local,default).GetAwaiter().GetResult() == newer);
        Require(feed.CheckAsync(stable.Version,default).GetAwaiter().GetResult() == stable);
        Require(local.CompareTo(older.Version) > 0 && newer.Version.CompareTo(local) > 0);
        Require(HelperVersion.Parse("0.2.6").CompareTo(newer.Version) > 0);
        foreach (string tag in new[] {"0.2.6-preview.-1","0.2.6.1","0.2.6-preview.03","../0.2.6","0.2.6\n","0.2.6-beta.1"})
            Require(!HelperVersion.TryParse(tag,out _));
        Refuse(() => older.RequireUpgrade(local));
        Refuse(() => newer.RequireUpgrade(newer.Version));
        Refuse(() => newer.RequireUpgrade(stable.Version));
        Refuse(() => (newer with { Sha256 = null }).RequireUpgrade(local));
        Refuse(() => (newer with { Size = long.MaxValue }).RequireUpgrade(local));
        newer.RequireUpgrade(local);
    }

    internal static void Download()
    {
        var release = Release("0.3.0-preview.1");
        var local = HelperVersion.Parse("0.2.6-preview.7");
        static HttpResponseMessage Redirect(string url) =>
            new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(url) } };
        foreach (var wrong in new[] { "http://release-assets.githubusercontent.com/a", "https://github.com.evil.test/",
            "https://x@objects.githubusercontent.com/a", "https://objects.githubusercontent.com:8080/a", "file:///abc" })
            Require(!UpdateFeed.IsCdn(new Uri(wrong)));
        using var memory = new MemoryStream();
        using var safe = new UpdateFeed(new Fake(url => url.AbsoluteUri == release.Url ?
            Redirect("https://release-assets.githubusercontent.com/fixture") :
            new HttpResponseMessage(HttpStatusCode.OK) {Content = new StringContent("abc")}));
        safe.DownloadAsync(local, release, memory, default).GetAwaiter().GetResult();
        Require(Encoding.ASCII.GetString(memory.ToArray()) == "abc");
        Refuse(() => safe.DownloadAsync(local, release, Stream.Null, new CancellationToken(true)).GetAwaiter().GetResult());
        using var unsafeRedirect = new UpdateFeed(new Fake(_ => Redirect("https://untrusted.invalid/")));
        Refuse(() => unsafeRedirect.DownloadAsync(local, release, Stream.Null,default).GetAwaiter().GetResult());
        using var offline = new UpdateFeed(new Fake(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        Refuse(() => offline.CheckAsync(local, default).GetAwaiter().GetResult());
        using var shortBody = new UpdateFeed(new Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) {Content = new StringContent("ab")}));
        Refuse(() => shortBody.DownloadAsync(local, release, Stream.Null,default).GetAwaiter().GetResult());
    }

    internal static void Edition(string root)
    {
        var test = Path.Combine(root, "edition");
        var app = Directory.CreateDirectory(Path.Combine(test, "app")).FullName;
        Require(!AppEdition.Read(app) && !AppEdition.SetupInProgress(app));
        File.WriteAllBytes(Path.Combine(test,AppEdition.SetupMarker),Array.Empty<byte>());
        Require(AppEdition.SetupInProgress(app));
        var variant = Path.Combine(app,AppEdition.WeChatMarker);
        File.WriteAllBytes(variant,Array.Empty<byte>());
        Refuse(() => AppEdition.Read(app));
        File.WriteAllBytes(Path.Combine(app,AppEdition.PortableMarker),Array.Empty<byte>());
        Require(AppEdition.Read(app));
        File.WriteAllText(variant,"invalid");
        Refuse(() => AppEdition.Read(app));
        var normal = new[] { UpdateHandoff.Flag, Guid.NewGuid().ToString("N"), MainWindow.TrayVersion };
        var wechat = normal.Append(UpdateHandoff.WeChatProtocol).ToArray();
        Require(UpdateHandoff.MatchesEdition(normal,false) && !UpdateHandoff.MatchesEdition(normal,true));
        Require(UpdateHandoff.MatchesEdition(wechat,true) && !UpdateHandoff.MatchesEdition(wechat,false));
        Require(!UpdateHandoff.MatchesEdition(normal.Append("--unrecognized").ToArray(),true));
    }

    internal static void Package(string root)
    {
        var exe = Environment.ProcessPath!;
        var expected = HelperVersion.Parse(MainWindow.TrayVersion);
        PortableUpdate.VerifyProduct(exe, expected);
        Refuse(() => PortableUpdate.VerifyProduct(exe, HelperVersion.Parse("999999.1.1")));
        var release = Release("0.3.0-preview.1");
        foreach (var extra in new[] {"../escape", "PreviewData/library.json", "app/ReplyMate.exe", "app/Helper.dll", "app/.quick-helper-portable-preview", "app/.quick-helper-wechat-only" })
        {
            using var file = new MemoryStream();
            using (var zip = new ZipArchive(file,ZipArchiveMode.Create,true))
            {
                foreach (var name in new[] {"app/.quick-helper-portable-preview","app/ReplyMate.exe","Start-Preview.cmd","CHANGELOG.md",extra})
                {
                    var item = zip.CreateEntry(release.Package + "/" + name);
                    if (name == "app/ReplyMate.exe") { using var output = item.Open(); output.WriteByte(1); }
                }
            }
            var staged = Path.Combine(root,"unsafe-image.bin");
            var package = release with { Size=file.Length, Sha256=Convert.ToHexString(SHA256.HashData(file.ToArray())) };
            Refuse(() => PortableUpdate.Extract(file,staged,package,default));
            Refuse(() => PortableUpdate.Extract(file,staged,package with { Sha256 = new string('0',64) },default));
            Require(!File.Exists(staged));
        }
        Require(UpdateHandoff.Open(new[] {UpdateHandoff.Flag,"not-a-guid",MainWindow.TrayVersion},true) == null);
    }

    internal static void Backup(string root)
    {
        var store = new LibraryStore(Path.Combine(root,"升级备份","PreviewData"));
        var part = store.WriteAssetCopy(new MemoryStream(Encoding.UTF8.GetBytes("仅验收图文附件")), "file","验收文件.txt");
        store.Change(data => {
            data.Settings.SearchHistory.Add("验收");
            data.Entries[0].Parts.Add(part);
            data.Entries[0].DeletedAt = DateTime.Now;
        });
        Refuse(() => PortableUpdate.Inspect(Path.Combine(root,"临时.exe"),store));
        var content = File.ReadAllBytes(store.DataFile);
        var copy = Path.Combine(root,"升级前.zip");
        PortableUpdate.WriteBackup(store,copy,default);
        using (var zip = ZipFile.OpenRead(copy))
        using (var json = zip.GetEntry("library.json")!.Open())
            Require(SHA256.HashData(content).SequenceEqual(SHA256.HashData(json)));
        var restored = new LibraryStore(Path.Combine(root,"还原测试"));
        restored.Restore(copy);
        Require(restored.Data.Settings.SearchHistory.Contains("验收") && restored.Data.Entries[0].DeletedAt != null &&
            File.ReadAllText(restored.AssetPath(restored.Data.Entries[0].Parts.Last())) == "仅验收图文附件");
        File.Delete(store.AssetPath(part)); // synthetic missing attachment must stop upgrade before swap
        Refuse(() => PortableUpdate.WriteBackup(store,Path.Combine(root,"缺少附件.zip"),default));
        Require(File.ReadAllBytes(store.DataFile).SequenceEqual(content));
    }
}
