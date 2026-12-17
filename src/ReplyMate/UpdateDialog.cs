using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ReplyMate;

public partial class MainWindow
{
    bool leavingAfterUpdate;
    void CheckForUpdates()
    {
        if (tray == null || busy || modal || ActiveDialog != null || leavingAfterUpdate) return;
        ShowFromTray();
        modal = true;
        try { ShowUpdateDialog(this,false); }
        finally { modal = false; }
        if (leavingAfterUpdate) Close();
    }

    bool ShowUpdateDialog(Window owner, bool pendingSettings)
    {
        if (busy || leavingAfterUpdate || PreviewClipboard.Active(handle))
        {
            ThemedPrompt.Notify(owner,"请等当前操作完成后，再检查更新。");
            return false;
        }
        var dialog = new UpdateDialog(store,pendingSettings) { Owner = owner };
        DesktopLink.UnregisterHotKey(handle,1);
        DesktopLink.UnregisterHotKey(handle,2);
        try { leavingAfterUpdate = dialog.ShowDialog() == true; }
        finally { if (!leavingAfterUpdate) RegisterKeys(); }
        return leavingAfterUpdate;
    }
}

internal sealed class UpdateDialog : AppDialog
{
    readonly LibraryStore store;
    readonly bool pendingSettings;
    readonly TextBlock title = new() { FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock versions = Ui.Label("本机版本  " + MainWindow.TrayVersion);
    readonly TextBlock notes = Ui.Label("");
    readonly TextBlock status = Ui.Label("");
    readonly ProgressBar progress = new() { Height = 4, Margin = new Thickness(4,10,4,8), IsIndeterminate = true };
    readonly Button close;
    readonly Button install;
    readonly UpdateFeed feed = new();
    CancellationTokenSource? pending;
    bool dismiss, committing;
    HelperRelease? release;
    HelperVersion current;

    public UpdateDialog(LibraryStore store, bool pendingSettings=false) : base(store.Data.Settings.Theme)
    {
        this.store = store;
        this.pendingSettings = pendingSettings;
        Title = "检查更新";
        Width = 486; Height = 382; MinWidth = 420; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var layout = new DockPanel { Margin = new Thickness(22) };
        var header = new StackPanel { Children = { title, versions, progress } };
        DockPanel.SetDock(header,Dock.Top); layout.Children.Add(header);
        close = Ui.Button("取消", Close);
        install = Ui.Button("下载并安装", async () => await InstallAsync(), true);
        install.Visibility = Visibility.Collapsed;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,10,0,0), Children = {close, install} };
        var footer = new StackPanel { Children = {status, actions} };
        DockPanel.SetDock(footer,Dock.Bottom); layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = notes });
        Content = layout;
        Loaded += async (_,_) => await RunAsync(CheckAsync,TimeSpan.FromSeconds(25));
        Closing += (_,e) =>
        {
            if (pending == null) return;
            e.Cancel = true;
            if (committing) return;
            dismiss = true;
            close.IsEnabled = false;
            title.Text = "正在取消…";
            pending.Cancel();
        };
        Closed += (_,_) => feed.Dispose();
    }

    async Task RunAsync(Func<CancellationToken,Task> operation, TimeSpan timeout)
    {
        if (pending != null) return;
        using var operationTimeout = new CancellationTokenSource(timeout);
        pending = operationTimeout;
        progress.Visibility = Visibility.Visible;
        try { await operation(operationTimeout.Token); }
        catch (Exception ex)
        {
            title.Text = committing ? "没有切换到新版" : "本次操作未完成";
            status.Text = ex switch
            {
                OperationCanceledException => "请求超时，请检查网络连接后重试。",
                HttpRequestException => "暂时无法连接 GitHub，请检查网络或稍后重试。当前程序和资料不受影响。",
                InvalidDataException => ex.Message,
                IOException or UnauthorizedAccessException => "无法读取或写入文件。请检查可用空间、目录权限和附件是否齐全。",
                JsonException => "暂时无法读取 GitHub 的版本记录，请稍后重试。",
                _ => "无法安全完成操作，请稍后重试。"
            };
            install.Visibility = Visibility.Collapsed;
        }
        finally
        {
            progress.Visibility = Visibility.Collapsed;
            pending = null;
            committing = false;
            close.Content = "关闭";
            close.IsEnabled = true;
            if (dismiss) Close();
        }
    }

    async Task CheckAsync(CancellationToken token)
    {
        title.Text = "正在检查更新…";
        status.Text = "仅访问项目的公开 GitHub 发布记录，不上传话术或附件。";
        current = HelperVersion.Parse(MainWindow.TrayVersion);
        release = await feed.CheckAsync(current, token);
        token.ThrowIfCancellationRequested();
        if (release == null)
        {
            title.Text = "尚无适用的公开版本";
            status.Text = "请稍后再检查更新。";
            return;
        }
        versions.Text += "     公开版本  " + release.Version;
        notes.Text = release.Notes.Length == 0 ? "该版本没有附带更新说明。" : release.Notes;
        int order = current.CompareTo(release.Version);
        if (order >= 0)
        {
            title.Text = order == 0 ? "已是最新版本" : "本机版本比公开版本更新";
            status.Text = order == 0 ? "无需更新。" : "保留本机版本，不会降级。";
            return;
        }
        title.Text = "发现新版本";
        release.RequireUpgrade(current);
        PortableUpdate.Inspect(Environment.ProcessPath!,store);
        if (pendingSettings)
        {
            status.Text = "还有未保存的设置。请先返回保存或取消修改，再检查更新并安装。";
            return;
        }
        status.Text = $"完整包 {release.Size / 1048576.0:F1} MB。确认后将备份本机话术、图片、文件和设置至 UpdateBackups，再更新并重启。"
            + (AppEdition.WeChatOnly ? "保留个人微信专用模式。" : "");
        install.Visibility = Visibility.Visible;
    }

    async Task InstallAsync()
    {
        if (pending != null || release == null || install.Visibility != Visibility.Visible) return;
        // This button is the explicit consent boundary. Checking or closing never downloads a package.
        install.Visibility = Visibility.Collapsed;
        close.Content = "取消";
        bool complete = false;
        await RunAsync(async token =>
        {
            title.Text = "准备更新到 " + release.Version;
            var report = new Progress<string>(text => { if (!committing && pending != null && !dismiss) status.Text = text; });
            using var update = new PortableUpdate(Environment.ProcessPath!,store);
            await Task.Run(() => update.PrepareAsync(feed,release,current,store,report,token), token);
            token.ThrowIfCancellationRequested();
            committing = true;
            close.IsEnabled = false;
            status.Text = "正在切换并验证新版窗口，请勿关闭程序…";
            await update.SwapAsync(() => ((App)Application.Current).StartReplacementAsync(release.Version));
            complete = true;
        },TimeSpan.FromMinutes(10));
        if (complete) DialogResult = true;
    }
}
