using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace ReplyMate;

internal static class WeChatAttachmentTrial
{
    internal static string? FixtureHash(ContentPart part) => (part.Kind,part.Name,part.Asset) switch
    {
        ("image","验收测试图片.png","abcdef1234567890abcdef1234567890.png") => "B987D9231C80217B4A191655AF05445CEA5A74BE185510458AD1C2C41695D882",
        ("file","验收测试文件.txt","1234567890abcdef1234567890abcdef.txt") => "A9B26AE59FC2CC052DE461549E071568137F3DE8E1755BFC0A42C82882A8EDA2",
        _ => null
    };

    internal static bool FixtureMatches(ContentPart part, string path)
    {
        var expected = FixtureHash(part);
        if (expected == null) return false;
        using var input = File.OpenRead(path);
        return input.Length is > 0 and <= 65536 &&
            string.Equals(Convert.ToHexString(SHA256.HashData(input)), expected, StringComparison.Ordinal);
    }

    // Version admission is only an entry gate. Current window, geometry,
    // session, editor and clipboard proof are still required independently.
    internal static bool ClientVersionAllowed(string processName, string? version, bool enterprise) =>
        enterprise
            ? string.Equals(processName,"WXWork",StringComparison.OrdinalIgnoreCase) && version=="5.0.16.6016"
            : string.Equals(processName,"Weixin",StringComparison.OrdinalIgnoreCase) && version is "4.2.1.49" or "4.2.1.52";

    internal static bool ClientVersionMatches(int pid, bool enterprise)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return ClientVersionAllowed(process.ProcessName, process.MainModule?.FileVersionInfo.FileVersion, enterprise);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
    }
}
