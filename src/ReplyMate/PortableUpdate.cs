using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ReplyMate;

// Only the executable is updated. The installed launcher, portable marker, PreviewData
// and arbitrary files outside the package are never an extraction destination.
internal sealed class PortableUpdate : IDisposable
{
    readonly string executable;
    readonly string folder;
    readonly FileStream libraryLock;
    string Staged => Path.Combine(folder, "incoming.bin");
    string Previous => Path.Combine(folder, "ReplyMate.previous");
    string Backup => Path.Combine(folder, "library.zip");
    byte[]? incomingHash;
    bool swapped;

    static void PlainPath(string path)
    {
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("更新目录包含链接或云盘占位文件。请将完整免安装版放在本机普通目录。");
    }

    internal static string Inspect(string executable, LibraryStore store)
    {
        var app = new FileInfo(executable);
        var parent = app.Directory?.Parent;
        if (parent == null || parent.Parent == null || app.Name != "ReplyMate.exe" || app.Directory!.Name != "app" ||
            !string.Equals(store.Root, Path.Combine(parent.FullName,"PreviewData"), StringComparison.OrdinalIgnoreCase) ||
            parent.FullName.StartsWith(@"\\", StringComparison.Ordinal) || !Environment.Is64BitProcess)
            throw new InvalidDataException("当前不是标准的 Windows x64 免安装版，仅可查看版本，未改动程序或资料。");
        var drive = new DriveInfo(parent.Root.FullName);
        if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS")
            throw new InvalidDataException("原位更新需要本机 NTFS 磁盘，当前目录仅可查看版本。");
        var marker = new FileInfo(Path.Combine(app.Directory.FullName,AppEdition.PortableMarker));
        if (!app.Exists || !marker.Exists || marker.Length != 0 || !File.Exists(store.DataFile) || !Directory.Exists(store.Assets))
            throw new InvalidDataException("缺少便携标记、程序或原资料库，已停止更新。请检查免安装版目录。");
        PlainPath(executable); PlainPath(marker.FullName); PlainPath(store.DataFile); PlainPath(store.Assets);
        if (AppEdition.SetupInProgress(app.Directory.FullName) || AppEdition.Read(app.Directory.FullName) != AppEdition.WeChatOnly)
            throw new InvalidDataException("安装正在进行或安装标记已变更，请完成安装并重新打开程序后再更新。");
        return parent.FullName;
    }

    internal PortableUpdate(string path, LibraryStore store)
    {
        executable = Path.GetFullPath(path);
        string root = Inspect(executable, store);
        string backups = Path.Combine(root,"UpdateBackups");
        Directory.CreateDirectory(backups);
        PlainPath(backups);
        folder = Path.Combine(backups, DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        PlainPath(folder);
        // Reads remain possible during handoff, writes and replacing library.json do not.
        libraryLock = File.OpenRead(store.DataFile);
    }

    internal async Task PrepareAsync(UpdateFeed feed, HelperRelease release, HelperVersion current,
        LibraryStore store, IProgress<string> status, CancellationToken token)
    {
        release.RequireUpgrade(current);
        VerifyProduct(executable, current);
        status.Report("正在下载完整更新包…");
        using (var package = new FileStream(Path.Combine(folder, "download.tmp"),FileMode.CreateNew,
            FileAccess.ReadWrite,FileShare.None,81920,FileOptions.DeleteOnClose | FileOptions.Asynchronous))
        {
            await feed.DownloadAsync(current, release, package, token).ConfigureAwait(false);
            status.Report("正在核对 SHA-256、文件清单和程序版本…");
            var hash = Extract(package, Staged, release, token);
            token.ThrowIfCancellationRequested();
            status.Report("正在备份并逐一核对话术、设置和附件…");
            WriteBackup(store, Backup, token);
            incomingHash = hash;
        }
    }

    internal static byte[] Extract(Stream package, string staged, HelperRelease release, CancellationToken token)
    {
        package.Position = 0;
        if (package.Length != release.Size || !string.Equals(release.Sha256,
            Convert.ToHexString(SHA256.HashData(package)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包 SHA-256 校验失败，请稍后重新下载。");
        package.Position = 0;
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, true);
        var prefix = release.Package + "/";
        // Older Windows ZipFile versions write backslashes. Never use an entry name as a path.
        var allowed = new System.Collections.Generic.Dictionary<string,long>(StringComparer.Ordinal) {
            [prefix + "app/" + AppEdition.PortableMarker] = 0,
            [prefix + "app/ReplyMate.exe"] = 256L * 1024 * 1024,
            [prefix + "Start-Preview.cmd"] = 16384,
            [prefix + "CHANGELOG.md"] = 2 * 1024 * 1024
        };
        ZipArchiveEntry? program = null;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\','/');
            int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (!allowed.Remove(name, out long limit) || entry.Length > limit || unixType is not (0 or 0x8000) ||
                (entry.ExternalAttributes & (int)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("发行包包含未知文件、重复路径或不安全的内容，未安装。");
            if (name == prefix + "app/ReplyMate.exe") program = entry;
        }
        if (allowed.Count != 0 || program == null || program.Length == 0)
            throw new InvalidDataException("发行包不完整，未安装。");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var input = program.Open())
        using (var output = new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            var buffer = new byte[81920];
            int count;
            while ((count = input.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                if (output.Position + count > program.Length) throw new InvalidDataException("程序长度异常。");
                hash.AppendData(buffer,0,count);
                output.Write(buffer,0,count);
            }
            if (output.Length != program.Length) throw new InvalidDataException("解压内容不完整。");
            output.Flush(true);
        }
        VerifyProduct(staged, release.Version);
        return hash.GetHashAndReset();
    }

    internal static void VerifyProduct(string path, HelperVersion expected)
    {
        using var file = File.OpenRead(path);
        using var reader = new PEReader(file);
        var header = reader.PEHeaders.CoffHeader;
        var meta = FileVersionInfo.GetVersionInfo(path);
        if (header.Machine != Machine.Amd64 || (header.Characteristics & Characteristics.Dll) != 0 ||
            meta.ProductName != "快捷小助手" || meta.OriginalFilename != "ReplyMate.dll" ||
            meta.ProductVersion?.Split('+')[0] != expected.ToString())
            throw new InvalidDataException("程序名称、架构或版本与发布记录不符，未安装。");
    }

    // Unlike reserializing an in-memory model, this also preserves unknown fields, deleted
    // entries and all asset files byte for byte. The normal restore path can open this zip.
    internal static void WriteBackup(LibraryStore store, string backup, CancellationToken token)
    {
        PlainPath(store.DataFile); PlainPath(store.Assets);
        using var file = new FileStream(backup, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var sources = Directory.EnumerateFileSystemEntries(store.Assets).Prepend(store.DataFile).ToArray();
        using (var output = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            foreach (var path in sources)
            {
                token.ThrowIfCancellationRequested();
                PlainPath(path);
                if (Directory.Exists(path)) throw new InvalidDataException("附件目录中有额外的文件夹，暂不能完成安全备份。");
                output.CreateEntryFromFile(path,Path.GetRelativePath(store.Root, path).Replace('\\','/'),CompressionLevel.NoCompression);
            }
        }
        file.Flush(true);
        file.Position = 0;
        using var check = new ZipArchive(file,ZipArchiveMode.Read,true);
        store.InspectBackup(check);
        foreach (var path in sources)
        {
            token.ThrowIfCancellationRequested();
            using var original = File.OpenRead(path);
            using var saved = check.GetEntry(Path.GetRelativePath(store.Root, path).Replace('\\','/'))?.Open();
            if (saved == null || !SHA256.HashData(original).SequenceEqual(SHA256.HashData(saved)))
                throw new InvalidDataException("升级前资料备份校验失败，未安装。");
        }
    }

    // Called once from the modal UI after staging. Keep the original app alive and
    // retain its exact image for rollback until the replacement has opened the same data.
    internal async Task SwapAsync(Func<Task> startAndConfirm)
    {
        if (swapped || incomingHash == null || !File.Exists(Backup)) throw new InvalidOperationException("更新包未就绪。");
        PlainPath(executable); PlainPath(Staged); PlainPath(Backup);
        byte[] oldHash;
        using (var old = File.OpenRead(executable)) oldHash = SHA256.HashData(old);
        try
        {
            File.Replace(Staged, executable, Previous);
            swapped = true;
            using var locked = File.OpenRead(executable);
            if (!SHA256.HashData(locked).SequenceEqual(incomingHash))
                throw new InvalidDataException("程序在更新过程中发生变化。");
            await startAndConfirm();
        }
        catch
        {
            try
            {
                if (swapped || !File.Exists(executable))
                {
                    PlainPath(Previous);
                    using (var old = File.OpenRead(Previous))
                        if (!SHA256.HashData(old).SequenceEqual(oldHash)) throw new InvalidDataException();
                    // The former image is still mapped in this process. On Windows
                    // ReplaceFile needs write access to its source and fails here;
                    // a same-volume rename with replacement does not.
                    File.Move(Previous, executable, true);
                }
                using var check = File.OpenRead(executable);
                if (!SHA256.HashData(check).SequenceEqual(oldHash)) throw new InvalidDataException();
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"还原未能完成。请保持当前窗口打开，恢复副本位于：\n{folder}", ex);
            }
            throw new InvalidDataException("新版无法安全替换或启动，已核对旧版仍可使用。请关闭占用程序文件的应用后再试。");
        }
    }

    public void Dispose()
    {
        libraryLock.Dispose();
        if (swapped) return; // Keep verified data backup and recovery image, never recursively delete.
        try
        {
            PlainPath(folder);
            File.Delete(Staged);
            File.Delete(Backup);
            Directory.Delete(folder, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }
}
