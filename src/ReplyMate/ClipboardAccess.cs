using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ReplyMate;
public static class ClipboardAccess
{
    [DllImport("user32.dll")] static extern IntPtr GetOpenClipboardWindow();
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    static string BusyMessage()
    {
        try
        {
            var window = GetOpenClipboardWindow();
            if (window != IntPtr.Zero)
            {
                GetWindowThreadProcessId(window, out var pid);
                using var process = Process.GetProcessById((int)pid);
                return "剪贴板被 " + process.ProcessName + " 占用，请稍后再试。";
            }
        }
        catch { }
        return "剪贴板暂时无法写入，请稍后再试。";
    }
    public static async Task Write(Action write, Func<int,Task>? delay = null)
    {
        delay ??= Task.Delay;
        for (int attempt=0;attempt<8;attempt++)
        {
            try { write(); return; }
            catch (COMException ex) when (ex.HResult == unchecked((int)0x800401D0))
            {
                if (attempt == 7) throw new InvalidOperationException(BusyMessage(),ex);
                await delay(40 + attempt*30);
            }
        }
    }
}
