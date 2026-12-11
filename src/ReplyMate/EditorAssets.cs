using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace ReplyMate;
internal sealed class EditorAssets(LibraryStore store)
{
    readonly HashSet<string> owned = new(StringComparer.OrdinalIgnoreCase);

    public ContentPart AddImage(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var data = new MemoryStream();
        encoder.Save(data);
        if (data.Length > 256L * 1024 * 1024) throw new InvalidOperationException("图片过大，请使用较小的图片。");
        data.Position = 0;
        return Track(store.WriteAssetCopy(data, "image", "粘贴图片-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png"));
    }

    public ContentPart Import(string path, string kind)
    {
        if (kind == "image") MainWindow.LoadBitmap(path, 64);
        return Track(store.ImportAsset(path, kind));
    }

    ContentPart Track(ContentPart part)
    {
        owned.Add(part.Asset);
        return part;
    }

    public void Replace(Entry draft, ContentPart current, string path)
    {
        int index = draft.Parts.IndexOf(current);
        if (index < 0 || current.Kind is not ("image" or "file")) throw new InvalidOperationException("找不到需要替换的附件。");
        // Validate first; failed replacement leaves both the draft and saved attachment intact.
        draft.Parts[index] = Import(path, current.Kind);
        Release(current.Asset, draft);
    }

    public void Remove(Entry draft, ContentPart part)
    {
        if (draft.Parts.Remove(part)) Release(part.Asset, draft);
    }

    // Call only after a successful save or after the editor has actually closed.
    public void FinishDraft()
    {
        foreach (var asset in owned.ToArray()) Release(asset, null);
    }

    void Release(string asset, Entry? draft)
    {
        if (!owned.Contains(asset)) return;
        bool ReferencesAsset(ContentPart part) => part.Kind != "text" && string.Equals(part.Asset, asset, StringComparison.OrdinalIgnoreCase);
        if (store.Data.Entries.Any(entry => entry.Parts.Any(ReferencesAsset)))
        {
            owned.Remove(asset); // Saved assets, including trash, no longer belong to the draft.
            return;
        }
        if (draft?.Parts.Any(ReferencesAsset) == true) return;

        try
        {
            File.Delete(Path.Combine(store.Assets, asset));
            owned.Remove(asset);
        }
        catch (IOException) { } // A locked copy can be retried when the draft is saved or closed.
        catch (UnauthorizedAccessException) { }
    }
}
