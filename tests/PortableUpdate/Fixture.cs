// Compiled only into throwaway builds by scripts/TestPortableUpdate.ps1.
// No production switch, configurable update origin or extra files in the public release.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ReplyMate;

internal sealed class FixtureFeed : HttpMessageHandler
{
    internal static readonly string Root = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
    internal static readonly string Case = File.ReadAllText(Path.Combine(Root, "fixture.txt")).Trim();
    internal static int Downloads;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var revision = Case switch { "wrong-version" => 11, "older" => 4, "equal" => 9, _ => 10 };
        var release = new HelperRelease(HelperVersion.Parse("91.0.0-preview." + revision),"本地离线样例",0,null);
        string payload = Path.Combine(Root,"..",release.Package + ".zip");
        if (request.RequestUri!.Host == "api.github.com")
        {
            if (Case == "offline") throw new HttpRequestException();
            var hash = Case switch {
                "corrupt" => new string('f',64), "missing-sha" => null, "equal" or "older" => new string('c',64),
                _ => File.ReadAllText(payload + ".sha256").Trim() };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new[] { new {
                tag_name = "v" + release.Version, draft = false, prerelease = true, body = release.Notes,
                assets = new[] { new { state = "uploaded", name = release.Package + ".zip", browser_download_url = release.Url,
                    size = File.Exists(payload) ? new FileInfo(payload).Length : 128, digest = hash == null ? null : "sha256:" + hash } } } })) };
        }
        if (request.RequestUri.AbsoluteUri != release.Url) throw new Exception("unexpected URL");
        Downloads++;
        if (Case == "cancel") await Task.Delay(20000,token);
        return new(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(payload)) };
    }
}

public partial class App
{
    public App()
    {
        Startup += (_,e) => {
            if (!File.Exists(Path.Combine(FixtureFeed.Root,"app",".quick-helper-portable-preview"))) Environment.Exit(80);
            var child = e.Args.Contains(UpdateHandoff.Flag);
            if (child && FixtureFeed.Case == "rollback") Environment.Exit(42);
            // A generic build predating this protocol accepts exactly three
            // arguments. The parent must not commit a child with that behavior.
            if (child && FixtureFeed.Case == "wechat-legacy" && e.Args.Length != 3) Environment.Exit(2);
            var watchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var clock = Stopwatch.StartNew();
            watchdog.Tick += (_,_) => {
                try
                {
                    if (clock.Elapsed.TotalSeconds > 65) throw new Exception("fixture timeout");
                    if (MainWindow is ReplyMate.MainWindow w && w.IsLoaded) w.Step(child);
                }
                catch (Exception ex) { Report(ex.ToString()); Environment.Exit(87); }
            };
            watchdog.Start();
        };
    }
    public static void Report(string result) => File.WriteAllText(Path.Combine(FixtureFeed.Root,"result.txt"),result);
}

public partial class MainWindow
{
    bool clicked, requested, settingsCheck;
    static System.Collections.Generic.IEnumerable<T> Controls<T>(DependencyObject item) where T:DependencyObject
    {
        for (var i=0; i<VisualTreeHelper.GetChildrenCount(item); ++i)
        {
            var child=VisualTreeHelper.GetChild(item,i);
            if (child is T t) yield return t;
            foreach (var nested in Controls<T>(child)) yield return nested;
        }
    }
    string DataProof()
    {
        string asset = store.AssetPath(store.Data.Entries[0].Parts.Last());
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.DataFile))) + ":" +
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asset)));
    }
    internal void Step(bool child)
    {
        var scenario = FixtureFeed.Case;
        bool wechat = scenario.StartsWith("wechat-",StringComparison.Ordinal);
        if (wechat!=AppEdition.WeChatOnly || DesktopLink.Supported("WXWork")==wechat ||
            DesktopLink.Supported("DingTalk")==wechat || !DesktopLink.Supported("Weixin"))
            throw new Exception("unexpected client policy");
        var manifest = Path.Combine(FixtureFeed.Root,"expected.txt");
        if (child)
        {
            if (!IsEnabled) return;
            if (scenario is not ("success" or "wechat-success") || TrayVersion != "91.0.0-preview.10" || File.ReadAllText(manifest) != DataProof())
                throw new Exception("restart did not preserve content");
            var saved = Directory.GetFiles(Path.Combine(FixtureFeed.Root,"UpdateBackups"),"library.zip",SearchOption.AllDirectories).Single();
            var snapshot = store.InspectBackup(saved);
            if (!snapshot.Settings.SearchHistory.Contains("本机验收") || snapshot.Entries[0].Parts.Count != 2)
                throw new Exception("backup mismatch");
            App.Report("PASS");
            Environment.Exit(0);
        }
        if (!clicked)
        {
            var file = store.WriteAssetCopy(new MemoryStream(new byte[] {0,1,2,3}), "file", "测试附件.txt");
            store.Change(d => { d.Settings.SearchHistory.Add("本机验收"); d.Entries[0].Parts.Add(file); });
            File.WriteAllText(manifest,DataProof());
            clicked = true;
            if (wechat) Dispatcher.InvokeAsync(()=>Settings_Click(this,new RoutedEventArgs()));
            else trayCommands!.Items.Cast<System.Windows.Forms.ToolStripItem>().Single(i => i.Text == "检查更新").PerformClick();
            return;
        }
        var settings = OwnedWindows.OfType<SettingsDialog>().FirstOrDefault();
        if (wechat && !settingsCheck && settings?.IsLoaded==true)
        {
            var body=(FrameworkElement)settings.Content;
            body.UpdateLayout();
            var button=Controls<Button>(body).Single(x=>Equals(x.Content,"检查更新"));
            if (!button.IsVisible || !button.IsEnabled || button.ActualWidth<20) throw new Exception("missing update button");
            if (scenario=="wechat-unsaved") Controls<ComboBox>(body).First().SelectedIndex=0;
            settingsCheck=true;
            Dispatcher.InvokeAsync(()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            return;
        }
        var popup = (settings?.OwnedWindows ?? OwnedWindows).OfType<UpdateDialog>().FirstOrDefault();
        if (popup == null)
        {
            if (scenario == "cancel" && requested && !modal) Finish();
            return;
        }
        if (popup.CanInstall && !requested)
        {
            if (scenario=="wechat-unsaved") throw new Exception("unsaved edits could be lost");
            if (FixtureFeed.Downloads != 0) throw new Exception("download started without consent");
            requested = true;
            popup.FixtureClick();
            return;
        }
        if (scenario == "cancel" && FixtureFeed.Downloads != 0 && popup.IsEnabled) { popup.Close(); return; }
        if (popup.Finished)
        {
            var expected = scenario switch {
                "older" => "比公开版本更新", "equal" => "已是最新版本", "offline" => "暂时无法连接",
                "missing-sha" => "缺少可验证", "corrupt" => "SHA-256 校验失败", "wrong-version" => "版本与发布记录不符",
                "rollback" or "wechat-legacy" => "已核对旧版仍可使用", "wechat-unsaved" => "未保存的设置", _ => "unexpected"
            };
            if (!popup.Message.Contains(expected)) throw new Exception(popup.Message);
            Finish();
        }
        void Finish()
        {
            if (File.ReadAllText(manifest) != DataProof() ||
                FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductVersion?.Split('+')[0] != "91.0.0-preview.9" ||
                FixtureFeed.Downloads != (requested ? 1 : 0)) throw new Exception("old version or data not preserved");
            App.Report("PASS");
            Environment.Exit(0);
        }
    }
}

internal sealed partial class UpdateDialog
{
    internal bool CanInstall => install.Visibility == Visibility.Visible && pending == null;
    internal void FixtureClick() => install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal bool Finished => pending == null && !CanInstall;
    internal string Message => title.Text + " " + status.Text;
}
