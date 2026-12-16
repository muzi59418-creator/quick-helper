using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ReplyMate;

public static class AttachmentTransfer
{
    // Keep library assets immutable. Chat apps receive a separate, named copy.
    // Content-based folders keep different files with the same name independent.
    public static string Prepare(string root, string source, string? name, Action<string>? verifyDestination = null)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = SHA256.HashData(input);
        var folder = Path.Combine(root, "transfer-cache", Convert.ToHexString(hash));
        var destination = Path.Combine(folder, SafeName(name, Path.GetExtension(source)));
        verifyDestination?.Invoke(destination);
        Directory.CreateDirectory(folder);
        verifyDestination?.Invoke(destination);
        if (File.Exists(destination))
        {
            using var existing = File.OpenRead(destination);
            if (SHA256.HashData(existing).SequenceEqual(hash)) return destination;
        }
        input.Position = 0;
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".writing");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }
            File.Move(temporary, destination, true);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static string SafeName(string? name, string extension)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' ')) return "附件" + extension;
        var stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3]));
        return reserved ? "附件" + extension : name;
    }
}
