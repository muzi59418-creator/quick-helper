using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ReplyMate;

public partial class App
{
    internal async Task StartReplacementAsync(HelperVersion version)
    {
        Dispatcher.VerifyAccess();
        if (instance == null) throw new InvalidOperationException("未找到资料库的独占锁。");
        // Retaining our handle keeps out normal launches during this short transfer.
        // A Mutex is thread-affine: release and reacquire only on this UI dispatcher.
        instance.ReleaseMutex();
        try { await UpdateHandoff.LaunchAsync(version); }
        catch
        {
            try
            {
                if (!instance.WaitOne(5000)) throw new InvalidOperationException("无法重新取得资料库的独占锁。");
            }
            catch (AbandonedMutexException) { } // An unsuccessful child exited while owning it; we now own it.
            throw;
        }
    }
}

// No shell, scripts, helper executable, downloaded command lines or paths from arguments.
// A fresh nonce identifies one local handoff. A normal invocation cannot open an existing library.
internal sealed class UpdateHandoff : IDisposable
{
    internal const string Flag = "--continue-update";
    // Previous versions accept exactly three arguments. The extra argument keeps
    // a WeChat-only installation from ever committing a generic-only replacement:
    // an old build fails the handoff before it opens the library. It is NOT a mode
    // override: the new process must independently observe the same install marker.
    internal const string WeChatProtocol = "--require-wechat-only-v1";
    readonly EventWaitHandle ready;
    readonly EventWaitHandle commit;

    UpdateHandoff(string nonce, bool parent)
    {
        var name = @"Local\QuickHelper_Update_" + nonce;
        ready = parent ? new EventWaitHandle(false,EventResetMode.ManualReset,name + "_ready") :
            EventWaitHandle.OpenExisting(name + "_ready");
        commit = parent ? new EventWaitHandle(false,EventResetMode.ManualReset,name + "_commit") :
            EventWaitHandle.OpenExisting(name + "_commit");
    }

    internal static UpdateHandoff? Open(string[] args, bool portable)
    {
        if (!portable || !MatchesEdition(args,AppEdition.WeChatOnly) || args[0] != Flag || !Guid.TryParseExact(args[1],"N",out _) ||
            args[2] != MainWindow.TrayVersion) return null;
        try { return new UpdateHandoff(args[1],false); }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException) { return null; }
    }

    internal static bool MatchesEdition(string[] args, bool weChatOnly) =>
        weChatOnly ? args.Length == 4 && args[3] == WeChatProtocol : args.Length == 3;

    internal static async Task LaunchAsync(HelperVersion version)
    {
        string path = Environment.ProcessPath ?? throw new InvalidOperationException();
        string nonce = Guid.NewGuid().ToString("N");
        using var handoff = new UpdateHandoff(nonce,true);
        var info = new ProcessStartInfo(path) {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!,
            ArgumentList = { Flag, nonce, version.ToString() }
        };
        if (AppEdition.WeChatOnly) info.ArgumentList.Add(WeChatProtocol);
        using var child = Process.Start(info) ?? throw new IOException("新版程序未启动。");
        try
        {
            var wait = Stopwatch.StartNew();
            while (!handoff.ready.WaitOne(0))
            {
                if (child.HasExited || wait.Elapsed > TimeSpan.FromSeconds(45))
                    throw new IOException("新版未能正常打开资料库。");
                await Task.Delay(100);
            }
            if (child.HasExited) throw new IOException("新版启动异常。");
            handoff.commit.Set();
        }
        catch
        {
            // Only our own uncommitted, input-disabled candidate, never another desktop application.
            if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); }
            throw;
        }
    }

    internal void ShowAfterCommit(MainWindow window)
    {
        window.Opacity = 0;
        window.IsEnabled = false;
        window.ShowActivated = false;
        window.Show();
        window.UpdateLayout();
        if (!window.IsLoaded || !window.IsVisible) throw new IOException("新版窗口未成功加载。");
        ready.Set();
        if (!commit.WaitOne(TimeSpan.FromSeconds(30))) throw new IOException("旧版本未确认切换。");
        window.IsEnabled = true;
        window.Opacity = 1;
        window.Activate();
        window.ShowActionNotice("已更新到 " + MainWindow.TrayVersion + "，升级前备份已保留。");
    }

    public void Dispose() { ready.Dispose(); commit.Dispose(); }
}
