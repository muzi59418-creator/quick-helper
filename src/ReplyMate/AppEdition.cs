using System;
using System.IO;

namespace ReplyMate;

// The install directory, not an imported library or a command-line option, selects
// the supported clients. Updates replace only ReplyMate.exe, never these markers.
internal static class AppEdition
{
    internal const string PortableMarker = ".quick-helper-portable-preview";
    internal const string WeChatMarker = ".quick-helper-wechat-only";
    internal const string SetupMarker = ".replymate-seed-in-progress";
    internal static bool WeChatOnly { get; private set; }

    internal static bool SetupInProgress(string appDirectory) =>
        File.Exists(Path.GetFullPath(Path.Combine(appDirectory, "..", SetupMarker)));

    internal static void Initialize() => WeChatOnly = Read(AppContext.BaseDirectory);

    internal static bool Read(string appDirectory)
    {
        var marker = Path.Combine(appDirectory, WeChatMarker);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(marker); }
        catch (FileNotFoundException) { return false; }

        var portable = new FileInfo(Path.Combine(appDirectory, PortableMarker));
        const FileAttributes invalid = FileAttributes.Directory | FileAttributes.ReparsePoint;
        if ((attributes & invalid) != 0 || new FileInfo(marker).Length != 0 ||
            !portable.Exists || (portable.Attributes & invalid) != 0 || portable.Length != 0)
            throw new InvalidDataException("微信版安装标记不完整，请重新安装完整程序。");
        return true;
    }
}
