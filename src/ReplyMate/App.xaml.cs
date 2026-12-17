using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace ReplyMate;
public partial class App : Application
{
    private Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // The installer may have registered a shortcut before committing the first
        // library. Don't create sample data, log into that library or acquire its lock.
        try
        {
            if (AppEdition.SetupInProgress(AppContext.BaseDirectory))
                throw new InvalidDataException("话术资料正在安装，请稍后重新打开。");
            AppEdition.Initialize();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!e.Args.Contains(UpdateHandoff.Flag) && !e.Args.Contains("--self-test"))
                ThemedPrompt.Notify(null, ex is InvalidDataException ? ex.Message : "无法读取程序安装标记，请检查安装目录。", "暂时无法启动");
            Shutdown(2); return;
        }
        if (e.Args.Contains("--self-test")) { Environment.Exit(SelfTests.Run(e.Args)); return; }
        if (e.Args.Contains("--diagnose-wecom")) { Environment.Exit(AppEdition.WeChatOnly ? 2 : WeComFocusDiagnostic.Run(e.Args)); return; }
        var dataArg = Array.IndexOf(e.Args, "--data-dir");
        var root = dataArg >= 0 && e.Args.Length > dataArg + 1 ? Path.GetFullPath(e.Args[dataArg + 1]) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReplyMate");
        bool portablePreview = AppEdition.WeChatOnly || File.Exists(Path.Combine(AppContext.BaseDirectory, AppEdition.PortableMarker));
        if (portablePreview)
            root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "PreviewData"));
        using var update = UpdateHandoff.Open(e.Args, portablePreview);
        if (e.Args.Contains(UpdateHandoff.Flag) && update == null) { Shutdown(2); return; }
        bool isolatedQa = e.Args.Contains("--wechat-draft-qa");
        if (isolatedQa && (dataArg < 0 || e.Args.Length <= dataArg + 1 ||
            !Path.GetFileName(root).StartsWith("qa-wechat-draft-", StringComparison.OrdinalIgnoreCase) ||
            File.Exists(Path.Combine(root,"library.json"))))
        { ThemedPrompt.Notify(null, "只允许在新建的微信测试资料库中启用该入口。"); Shutdown(2); return; }
        // The normal preview launcher selects a separate library; never turn on
        // the experimental composer for the default or any existing real library.
        bool visibleDraftTrial = !isolatedQa && dataArg >= 0 &&
            Path.GetFileName(root).StartsWith("trial-draft-", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(root,".synthetic-draft-trial"));
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..20];
        instance = new Mutex(true, "Local\\ReplyMate_" + key, out var created);
        if (update != null)
        {
            if (created || !instance.WaitOne(0) || !File.Exists(Path.Combine(root, "library.json"))) { Shutdown(2); return; }
        }
        else if (!created) { ThemedPrompt.Notify(null, "这个资料库已经打开，请点击系统托盘里的“回复小精灵”图标。", "回复小精灵"); Shutdown(); return; }
        DispatcherUnhandledException += (_, ex) => { Log(root, ex.Exception); ThemedPrompt.Notify(null, "操作未完成，已保留现有资料。\n" + ex.Exception.Message, "请重试"); ex.Handled = true; };
        try
        {
            var store = new LibraryStore(root);
            if (isolatedQa) SeedWeChatQa(store);
            var arrow=WeChatArrowTrial.Read(
#if WECHAT_ARROW_QA
                true,
#else
                false,
#endif
                portablePreview && !isolatedQa && !visibleDraftTrial && update==null,e.Args,
                ()=>Path.GetFileName(root)=="PreviewData" &&
                    Path.GetFileName(Path.GetDirectoryName(root))?.StartsWith("qa23-arrow-",StringComparison.Ordinal)==true &&
                    File.Exists(Path.Combine(root,".wechat-arrow-trial")) &&
                    new FileInfo(Path.Combine(root,".wechat-arrow-trial")).Length==0);
            var window = new MainWindow(store, isolatedQa, visibleDraftTrial, visibleDraftTrial && File.Exists(Path.Combine(root,".synthetic-attachment-trial")), !isolatedQa && !visibleDraftTrial,arrow);
#if WECHAT_ARROW_QA
            if (portablePreview && !isolatedQa && !visibleDraftTrial && update==null)
                WeChatArrowTrace.Start(root,e.Args);
#endif
            if (arrow!=null)
            {
                window.Title="回复小精灵 微信左箭头验收";
                window.ShowInTaskbar=true;
            }
#if WECHAT_ARROW_QA
            else if (WeChatArrowTrace.Enabled)
            {
                window.Title="回复小精灵 微信常规操作验收";
                window.ShowInTaskbar=true;
            }
#endif
            // A packaged-binary accessibility check may expose its isolated
            // synthetic sidebar to the test harness. Normal launches retain
            // the tray-only main window and cannot opt in from live libraries.
            if (portablePreview && e.Args.Contains("--synthetic-ui-check") &&
                File.Exists(Path.Combine(root,".synthetic-ui-check")) &&
                Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(root)))=="preview21-real-acceptance")
            {
                window.Title="回复小精灵 发布包验收";
                window.ShowInTaskbar=true;
            }
#if DRAFT_QA_TRACE
            if (portablePreview && update==null && !isolatedQa && !visibleDraftTrial &&
                e.Args.Contains("--synthetic-ui-check") && DraftTrace.ScopedUi(new DirectoryInfo(AppContext.BaseDirectory),root))
            {
                window.Title="回复小精灵 微信复制验收";
                window.ShowInTaskbar=true;
            }
#endif
            MainWindow = window;
            if (update == null) window.Show();
            else update.ShowAfterCommit(window);
        }
        catch (Exception ex)
        {
            if (update != null) { Environment.Exit(1); return; } // Do not save from a failed startup.
            Log(root, ex); ThemedPrompt.Notify(null, "无法打开资料库，原文件没有被覆盖。\n" + ex.Message, "启动失败"); Shutdown(1);
        }
    }
    static void SeedWeChatQa(LibraryStore store) => store.Change(data =>
    {
        data.Entries.Clear();
        var category = data.Categories.First().Id;
        data.Entries.Add(new Entry { Id = WeChatQaSamples.FirstId, CategoryId = category, Title = "双击验收 A", Parts = new() { new() { Text = WeChatQaSamples.FirstText } } });
        data.Entries.Add(new Entry { Id = WeChatQaSamples.SecondId, CategoryId = category, Title = "双击验收 B", Parts = new() { new() { Text = WeChatQaSamples.SecondText } } });
        data.Settings.DirectSend = false;
    });
    static void Log(string root, Exception ex) { try { Directory.CreateDirectory(root); File.AppendAllText(Path.Combine(root, "errors.log"), DateTime.Now + " " + ex + Environment.NewLine); } catch { } }
    protected override void OnExit(ExitEventArgs e) { instance?.Dispose(); base.OnExit(e); }
}
