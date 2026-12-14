using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ReplyMate;
public sealed class LibraryStore
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public string Root { get; }
    public string Assets => Path.Combine(Root, "assets");
    public string DataFile => Path.Combine(Root, "library.json");
    public Library Data { get; private set; }
    public LibraryStore(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root); Directory.CreateDirectory(Assets);
        if (File.Exists(DataFile)) { Data = Read(DataFile); Validate(Data); }
        else { Data = Seed(); Save(); }
    }
    public static Library Read(string path) => JsonSerializer.Deserialize<Library>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("资料文件为空。");
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
    public void Change(Action<Library> action)
    {
        var previous = Clone(Data);
        try { action(Data); Validate(Data); Save(); } catch { Data = previous; throw; }
    }
    public Entry SaveEntry(Entry draft, IReadOnlyList<Category> newCategories, string? insertAfterId)
    {
        var saved = Clone(draft);
        saved.Parts.RemoveAll(part => part.Kind == "text" && string.IsNullOrWhiteSpace(part.Text));
        if (saved.Parts.Count == 0) throw new InvalidOperationException("请至少填写一段文字，或添加一个图片、文件。");
        saved.Title = saved.Title.Trim();
        var titleColor = ReplyTitleColors.Normalize(saved.TitleColor);
        saved.TitleColor = titleColor == "" ? null : titleColor;
        if (saved.Title.Length == 0) saved.Title = MakeEntryTitle(saved.Parts);
        saved.UpdatedAt = DateTime.Now;

        Change(library => {
            library.Categories.AddRange(newCategories.Select(category => Clone(category)));
            var existing = library.Entries.FindIndex(entry => entry.Id == saved.Id);
            if (existing >= 0)
            {
                library.Entries[existing] = saved;
                return;
            }

            var ordered = library.Entries.OrderBy(entry => entry.Order).ThenBy(entry => entry.Title).ToList();
            var anchor = ordered.FindIndex(entry => entry.Id == insertAfterId && entry.CategoryId == saved.CategoryId && entry.DeletedAt == null);
            ordered.Insert(anchor >= 0 ? anchor + 1 : ordered.Count, saved);
            for (var index = 0; index < ordered.Count; index++) ordered[index].Order = index;
            library.Entries.Add(saved);
        });
        return saved;
    }
    static string MakeEntryTitle(IReadOnlyList<ContentPart> parts)
    {
        var firstText = parts.FirstOrDefault(part => part.Kind == "text");
        if (firstText == null) return string.IsNullOrWhiteSpace(parts[0].Name) ? "附件" : parts[0].Name;

        var text = firstText.Text.Trim().ReplaceLineEndings(" ");
        var elements = new StringInfo(text);
        return elements.LengthInTextElements <= 32 ? text : elements.SubstringByTextElements(0, 32);
    }
    public void MoveEntryToTrash(string id)
    {
        Change(d =>
        {
            var entry = d.Entries.FirstOrDefault(e => e.Id == id) ?? throw new InvalidOperationException("找不到这条资料。");
            entry.DeletedAt = DateTime.Now;
        });
    }
    public void RestoreEntry(string id)
    {
        Change(d =>
        {
            var entry = d.Entries.FirstOrDefault(e => e.Id == id) ?? throw new InvalidOperationException("找不到这条资料。");
            entry.DeletedAt = null;
        });
    }
    public void DeleteEmptyCategory(string id)
    {
        Change(d =>
        {
            if (!d.Categories.Any(c => c.Id == id)) throw new InvalidOperationException("找不到这个分类。");
            if (d.Categories.Count <= 1 || d.Entries.Any(e => e.CategoryId == id) || d.Categories.Any(c => c.ParentId == id))
                throw new InvalidOperationException("请先移动该分类中的资料（含回收站）及子分类，并至少保留一个分类。");
            d.Categories.RemoveAll(c => c.Id == id);
        });
    }
    internal bool TryRecordUse(string? id)
    {
        if (id == null || Data.Entries.FirstOrDefault(entry => entry.Id == id) is not { } entry)
            return true;

        var previousUse = entry.UsedAt;
        try
        {
            Change(_ => entry.UsedAt = DateTime.Now);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            entry.UsedAt = previousUse;
            return false;
        }
    }
    public void Save()
    {
        Validate(Data);
        var temp = DataFile + ".tmp";
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Data, Json));
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
        if (File.Exists(DataFile))
        {
            var daily = Path.Combine(Root, "recovery", DateTime.Today.ToString("yyyy-MM-dd") + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(daily)!);
            if (!File.Exists(daily)) File.Copy(DataFile, daily);
            File.Replace(temp, DataFile, DataFile + ".previous", true);
        }
        else File.Move(temp, DataFile);
    }
    public static void Validate(Library lib)
    {
        if (lib.Version != 1) throw new InvalidDataException("不支持这个资料库版本。");
        if (lib.Categories == null || lib.Entries == null || lib.Settings == null) throw new InvalidDataException("资料库结构不完整。");
        if (lib.Categories.Count == 0) throw new InvalidDataException("资料库至少需要一个分类。");
        var ids = new HashSet<string>();
        foreach (var c in lib.Categories)
        {
            if (string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.Name) || !ids.Add(c.Id)) throw new InvalidDataException("分类名称或编号无效。");
            if (c.ParentId != null && !lib.Categories.Any(p => p.Id == c.ParentId && p.ParentId == null && p.Id != c.Id)) throw new InvalidDataException("分类最多两级，且必须有有效的上级分类。");
        }
        ids.Clear();
        foreach (var e in lib.Entries)
        {
            if (string.IsNullOrWhiteSpace(e.Id) || !ids.Add(e.Id) || !lib.Categories.Any(c => c.Id == e.CategoryId)) throw new InvalidDataException("话术编号或分类无效。");
            if (string.IsNullOrWhiteSpace(e.Title) || e.Parts == null || e.Parts.Count == 0) throw new InvalidDataException("话术必须有标题和内容。");
            foreach (var p in e.Parts)
            {
                if (p.Kind is not ("text" or "image" or "file")) throw new InvalidDataException("未知内容类型。");
                if (p.Kind == "text" && string.IsNullOrWhiteSpace(p.Text)) throw new InvalidDataException("文字段不能为空。");
                if (p.Kind != "text" && (string.IsNullOrWhiteSpace(p.Asset) || Path.GetFileName(p.Asset) != p.Asset || p.Asset.Contains(':') || p.Asset is "." or "..")) throw new InvalidDataException("附件路径无效。");
            }
        }
        var s = lib.Settings;
        s.SearchHistory ??= new();
        s.CategoryRailHeight = double.IsFinite(s.CategoryRailHeight) ? Math.Clamp(s.CategoryRailHeight, 90, 700) : 200;
        lib.Groups ??= new() { new SpeechGroup { Id = "default", Name = "默认" } };
        var groupIds = new HashSet<string>();
        foreach (var group in lib.Groups) if (string.IsNullOrWhiteSpace(group.Id) || string.IsNullOrWhiteSpace(group.Name) || !groupIds.Add(group.Id)) throw new InvalidDataException("话术分组不正确。");
        foreach (var c in lib.Categories)
        {
            if (c.ParentId != null) c.GroupId = FindCategory(lib, c.ParentId).GroupId;
            if (c.GroupId != null && !groupIds.Contains(c.GroupId)) throw new InvalidDataException("分类所在分组不存在。");
        }
        s.Theme = Preferences.NormalizeTheme(s.Theme);
        if (s.DoubleClickAction is not ("fill" or "copy" or "preview")) s.DoubleClickAction = "preview";
        if (!double.IsFinite(s.Width) || !double.IsFinite(s.Height) || !double.IsFinite(s.Left) || !double.IsFinite(s.Top) || !double.IsFinite(s.FontSize)) throw new InvalidDataException("窗口设置无效。");
        s.Width = Math.Clamp(s.Width, 340, 700); s.Height = Math.Clamp(s.Height, 600, 1400); s.FontSize = Math.Clamp(s.FontSize, 12, 20);
    }
    public ContentPart ImportAsset(string path, string kind)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("找不到该文件。", path);
        using var source = File.OpenRead(path);
        if (source.Length > 256L * 1024 * 1024) throw new InvalidDataException("单个附件请小于 256 MB。");
        return WriteAssetCopy(source, kind, Path.GetFileName(path));
    }
    internal ContentPart WriteAssetCopy(Stream source, string kind, string name)
    {
        var extension = Path.GetExtension(name);
        if (extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("附件扩展名无效。");
        var asset = Guid.NewGuid().ToString("N") + extension;
        var destination = Path.Combine(Assets, asset);
        var temporary = destination + ".writing";
        bool createdTemporary = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                createdTemporary = true;
                source.CopyTo(output);
            }
            File.Move(temporary, destination);
            createdTemporary = false;
            return new ContentPart { Kind = kind, Asset = asset, Name = name };
        }
        finally
        {
            if (createdTemporary)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
    public string AssetPath(ContentPart p)
    {
        var path = Path.GetFullPath(Path.Combine(Assets, p.Asset));
        if (!path.StartsWith(Assets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("附件路径越界。");
        if (!File.Exists(path)) throw new FileNotFoundException("附件不在资料库中，请从备份恢复：" + p.Name);
        return path;
    }
    public string TransferAssetPath(ContentPart part) => AttachmentTransfer.Prepare(Root, AssetPath(part), part.Name);
    public IEnumerable<Entry> Query(string category, string type, string query)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var list = Data.Entries.Where(e => category == "trash" ? e.DeletedAt != null : e.DeletedAt == null);
        if (category == "favorites") list = list.Where(e => e.Favorite);
        else if (category == "recent") list = list.Where(e => e.UsedAt != null);
        else if (category is not ("all" or "trash"))
        {
            var included = Data.Categories.Where(c => c.ParentId == category).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            included.Add(category);
            list = list.Where(e => included.Contains(e.CategoryId));
        }
        if (type != "all") list = list.Where(e => e.Parts.Any(p => p.Kind == type));
        if (tokens.Length == 0)
            return category == "recent" ? list.OrderByDescending(e => e.UsedAt) : list.OrderBy(e => e.Order).ThenBy(e => e.Title);

        var paths = CategoryPaths();
        var phrase = string.Join(" ", tokens);
        return list.Select(e => (Entry: e, Score: SearchScore(e, tokens, phrase, paths.GetValueOrDefault(e.CategoryId, "未分类"))))
            .Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score)
            .ThenByDescending(match => category == "recent" ? match.Entry.UsedAt : null)
            .ThenBy(match => match.Entry.Order).ThenBy(match => match.Entry.Title)
            .Select(match => match.Entry);
    }
    public bool ReorderEntry(string id, string category, string type, string query, int delta)
    {
        if (delta != -1 && delta != 1) throw new ArgumentOutOfRangeException(nameof(delta));
        if (query.Length > 0 || category is "recent" or "trash") return false;
        var visible = Query(category, type, "").ToList();
        int index = visible.FindIndex(e => e.Id == id), neighborIndex = index + delta;
        if (index < 0 || neighborIndex < 0 || neighborIndex >= visible.Count) return false;

        // A type filter hides rows, but an up/down click must cross the next visible row.
        var scoped = Query(category, "all", "").ToList();
        var moving = visible[index]; var neighbor = visible[neighborIndex];
        scoped.Remove(moving);
        int destination = scoped.FindIndex(e => e.Id == neighbor.Id) + (delta > 0 ? 1 : 0);
        scoped.Insert(destination, moving);

        // Keep every row outside this category/favorites view in its original global slot.
        // Include trash and resolve existing duplicate ranks using the same stable ordering
        // as Query before assigning unique ranks, so unrelated categories do not jump.
        var all = Data.Entries.OrderBy(e => e.Order).ThenBy(e => e.Title).ToList();
        var scopedIds = scoped.Select(e => e.Id).ToHashSet();
        int next = 0;
        for (int i = 0; i < all.Count; i++) if (scopedIds.Contains(all[i].Id)) all[i] = scoped[next++];
        Change(_ => { for (int i = 0; i < all.Count; i++) all[i].Order = i; });
        return true;
    }
    public bool ReorderCategory(string id, string anchorId, bool after)
    {
        var a = Data.Categories.FirstOrDefault(c => c.Id == id);
        var b = Data.Categories.FirstOrDefault(c => c.Id == anchorId);
        if (a == null || b == null || a == b || a.ParentId != b.ParentId || (a.ParentId == null && a.GroupId != b.GroupId)) return false;
        var peers = Data.Categories.Where(c => c.ParentId == a.ParentId && (a.ParentId != null || c.GroupId == a.GroupId)).ToList();
        peers.Remove(a); peers.Insert(peers.IndexOf(b) + (after ? 1 : 0), a);
        Change(d => { int j = 0; for (int i = 0; i < d.Categories.Count; i++)
            if (d.Categories[i].ParentId == a.ParentId && (a.ParentId != null || d.Categories[i].GroupId == a.GroupId)) d.Categories[i] = peers[j++]; });
        return true;
    }
    public bool ReorderEntry(string id, string anchorId, bool after)
    {
        var a = Data.Entries.FirstOrDefault(e => e.Id == id && e.DeletedAt == null);
        var b = Data.Entries.FirstOrDefault(e => e.Id == anchorId && e.DeletedAt == null);
        if (a == null || b == null || a == b || a.CategoryId != b.CategoryId) return false;
        var order = Data.Entries.OrderBy(e => e.Order).ThenBy(e => e.Title).ToList();
        bool InScope(Entry e) => e.CategoryId == a.CategoryId && e.DeletedAt == null;
        var peers = order.Where(InScope).ToList();
        peers.Remove(a); peers.Insert(peers.IndexOf(b) + (after ? 1 : 0), a);
        int j = 0;
        for (int i = 0; i < order.Count; i++) if (InScope(order[i])) order[i] = peers[j++];
        Change(_ => { for (int i = 0; i < order.Count; i++) order[i].Order = i; });
        return true;
    }
    static Category FindCategory(Library d, string id) =>
        d.Categories.FirstOrDefault(c => c.Id == id) ?? throw new InvalidOperationException("找不到分类。");
    static HashSet<string> CategoryTree(Library d, string id) =>
        d.Categories.Where(c => c.Id == id || c.ParentId == id).Select(c => c.Id).ToHashSet();
    static void CheckCategoryParent(Library d, string id, string? parentId)
    {
        if (parentId != null && (parentId == id || FindCategory(d, parentId).ParentId != null ||
            d.Categories.Any(c => c.ParentId == id)))
            throw new InvalidOperationException("分类最多两级，且不能移入自身。");
    }
    public void MoveCategory(string id, string? parentId)
    {
        if (FindCategory(Data, id).ParentId == parentId) return;
        Change(d => {
            var item = FindCategory(d, id);
            CheckCategoryParent(d, id, parentId);
            if (d.Categories.Any(c => c.Id != id && c.ParentId == parentId &&
                string.Equals(c.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("目标位置已有同名分类。");
            d.Categories.Remove(item); item.ParentId = parentId; d.Categories.Add(item);
        });
    }
    public string CopyCategory(string id, string? parentId) => CopyCategoryCore(id,parentId,false,null);
    string CopyCategoryCore(string id,string? parentId,bool useGroup,string? groupId)
    {
        string newId = Guid.NewGuid().ToString("N");
        Change(d => {
            var source = FindCategory(d, id);
            CheckCategoryParent(d, id, parentId);
            if (useGroup && (source.ParentId!=null || (groupId!=null&&!d.Groups.Any(g=>g.Id==groupId))))
                throw new InvalidOperationException("找不到目标分组，或选择的不是一级分类。");
            var destinationGroup=useGroup ? groupId : parentId==null ? source.GroupId : FindCategory(d,parentId).GroupId;
            var tree = CategoryTree(d, id);
            var categories = d.Categories.Where(c => tree.Contains(c.Id)).ToArray();
            var map = categories.ToDictionary(c => c.Id, c => c.Id == id ? newId : Guid.NewGuid().ToString("N"));
            var name = source.Name;
            for (int i = 1; d.Categories.Any(c => c.ParentId == parentId && c.GroupId==destinationGroup && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
                name = source.Name + "（副本" + (i == 1 ? "" : " " + i) + "）";
            foreach (var item in categories)
            {
                var copy = Clone(item); copy.Id = map[item.Id]; copy.ParentId = item.Id == id ? parentId : newId; copy.GroupId = destinationGroup;
                if (item.Id == id) copy.Name = name;
                d.Categories.Add(copy);
            }
            var entries = d.Entries.OrderBy(e => e.Order).ThenBy(e => e.Title).ToArray();
            for (int i = 0; i < entries.Length; i++) entries[i].Order = i;
            foreach (var entry in entries.Where(e => e.DeletedAt == null && tree.Contains(e.CategoryId)))
            {
                var copy = Clone(entry); copy.Id = Guid.NewGuid().ToString("N"); copy.CategoryId = map[entry.CategoryId];
                copy.Order = d.Entries.Count; copy.UsedAt = null; copy.Shortcut = null; d.Entries.Add(copy);
            }
        });
        return newId;
    }
    public string DeleteCategoryKeepingEntries(string id, bool trashEntries = false)
    {
        string fallback = "";
        Change(d => {
            var source = FindCategory(d, id);
            var tree = CategoryTree(d, id);
            var target = source.ParentId != null ? FindCategory(d, source.ParentId)
                : d.Categories.FirstOrDefault(c => c.ParentId == null && c.GroupId == source.GroupId && !tree.Contains(c.Id) && c.Name == "默认话术");
            if (target == null) { target = new Category { Name = "默认话术", GroupId = source.GroupId }; d.Categories.Add(target); }
            fallback = target.Id;
            foreach (var e in d.Entries.Where(e => tree.Contains(e.CategoryId))) { e.CategoryId = target.Id; if(trashEntries && e.DeletedAt==null)e.DeletedAt=DateTime.Now; }
            if (d.Settings.DefaultCategoryId is string old && tree.Contains(old)) d.Settings.DefaultCategoryId = target.Id;
            d.Categories.RemoveAll(c => tree.Contains(c.Id));
        });
        return fallback;
    }
    public IReadOnlyList<Entry> EntriesInCategory(string id, bool includeDescendants = true)
    {
        FindCategory(Data, id);
        var ids = includeDescendants ? CategoryTree(Data, id) : new HashSet<string> { id };
        return Data.Entries.Where(e => e.DeletedAt == null && ids.Contains(e.CategoryId))
            .OrderBy(e => e.Order).ThenBy(e => e.Title).Select(e => Clone(e)).ToArray();
    }

    public string CopyCategoryToGroup(string id,string? groupId) => CopyCategoryCore(id,null,true,groupId);
    public void MoveCategoryToGroup(string id, string? groupId)
    {
        Change(d => {
            var category = FindCategory(d, id);
            if (category.ParentId != null) throw new InvalidOperationException("请移动一级分类。");
            if (groupId != null && !d.Groups.Any(g => g.Id == groupId))
                throw new InvalidOperationException("找不到目标分组。");
            if (d.Categories.Any(c => c.Id != id && c.ParentId == null && c.GroupId == groupId &&
                string.Equals(c.Name, category.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("目标分组已有同名分类。");
            category.GroupId = groupId;
        });
    }

    public void DeleteGroupKeepingEntries(string id)
    {
        Change(d => {
            if (d.Groups.RemoveAll(g => g.Id == id) != 1) throw new InvalidOperationException("找不到分组。");
            foreach (var root in d.Categories.Where(c => c.ParentId == null && c.GroupId == id).ToArray())
            {
                var original = root.Name;
                for (int i = 1; d.Categories.Any(c => c.Id != root.Id && c.ParentId == null && c.GroupId == null &&
                    string.Equals(c.Name, root.Name, StringComparison.OrdinalIgnoreCase)); i++)
                    root.Name = original + "（迁入 " + i + "）";
                root.GroupId = null;
            }
        });
    }

    static int SearchScore(Entry entry, string[] tokens, string phrase, string category)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        int score = entry.Title.Equals(phrase, comparison) ? 10000 : 0;
        string? summary = null;
        foreach (var token in tokens)
        {
            // Tokens contain no ASCII spaces, so they cannot cross the separators between fields.
            if (entry.Title.StartsWith(token, comparison)) score += 500;
            else if (entry.Title.Contains(token, comparison)) score += 300;
            else if (entry.Tags.Contains(token, comparison)) score += 200;
            else if ((summary ??= entry.Summary).Contains(token, comparison)) score += 50;
            else if (category.Contains(token, comparison)) score += 20;
            else return 0;
        }
        return score;
    }
    internal Dictionary<string, string> CategoryPaths()
    {
        var paths = Data.Categories.ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
        foreach (var category in Data.Categories)
            if (category.ParentId != null) paths[category.Id] = paths[category.ParentId] + " / " + category.Name;
        return paths;
    }
    public string CategoryName(string id)
    {
        var c = Data.Categories.FirstOrDefault(x => x.Id == id);
        if (c == null) return "未分类";
        return c.ParentId == null ? c.Name : Data.Categories.First(x => x.Id == c.ParentId).Name + " / " + c.Name;
    }
    public string Backup(string path)
    {
        Save();
        return WriteBackup(path);
    }
    string WriteBackup(string path)
    {
        var dest = Path.GetFullPath(path);
        if (dest.Equals(DataFile, StringComparison.OrdinalIgnoreCase) || dest.StartsWith(Assets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("备份不能覆盖资料库本身。");
        var temp = dest + "." + Guid.NewGuid().ToString("N") + ".writing";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var json = zip.CreateEntry("library.json").Open()) JsonSerializer.Serialize(json, Data, Json);
                foreach (var asset in Data.Entries.SelectMany(e => e.Parts).Where(p => p.Kind != "text").GroupBy(p => p.Asset).Select(g => g.First())) zip.CreateEntryFromFile(AssetPath(asset), "assets/" + asset.Asset);
            }
            File.Move(temp, dest, true); return dest;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public Library InspectBackup(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return InspectBackup(zip);
    }
    internal Library InspectBackup(ZipArchive zip)
    {
        if (zip.Entries.Count > 50000 || zip.Entries.Sum(e => e.Length) > 4L * 1024 * 1024 * 1024) throw new InvalidDataException("备份过大，请分批整理。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in zip.Entries)
        {
            if (!names.Add(f.FullName) || f.FullName.Contains("..") || f.FullName.Contains('\\') || f.FullName.StartsWith('/') || f.FullName.Contains(':')) throw new InvalidDataException("备份包含不安全或重复路径。");
            if (f.FullName != "library.json" && !(f.FullName.StartsWith("assets/") && f.FullName.Split('/').Length == 2)) throw new InvalidDataException("备份包含未知文件。");
        }
        var json = zip.GetEntry("library.json") ?? throw new InvalidDataException("不是有效的完整备份。");
        if (json.Length > 100 * 1024 * 1024) throw new InvalidDataException("资料清单过大。");
        using var stream = new MemoryStream((int)json.Length);
        CopyCheckedEntry(json, stream, new byte[64 * 1024]);
        stream.Position = 0;
        var lib = JsonSerializer.Deserialize<Library>(stream, Json) ?? throw new InvalidDataException("备份内容为空。"); Validate(lib);
        foreach (var p in lib.Entries.SelectMany(e => e.Parts).Where(p => p.Kind != "text")) if (zip.GetEntry("assets/" + p.Asset) == null) throw new InvalidDataException("备份缺少附件：" + p.Name);
        return lib;
    }
    public void Restore(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        Restore(zip);
    }
    internal void Restore(ZipArchive zip)
    {
        var restored = InspectBackup(zip);
        var previous = Data;
        var newCopies = new List<string>();
        try
        {
            var mapping = new Dictionary<string, string>();
            var buffer = new byte[64 * 1024];
            foreach (var part in restored.Entries.SelectMany(e => e.Parts).Where(p => p.Kind != "text"))
            {
                if (!mapping.TryGetValue(part.Asset, out var name))
                {
                    name = Guid.NewGuid().ToString("N") + Path.GetExtension(part.Asset);
                    var path = Path.Combine(Assets, name);
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    newCopies.Add(path);
                    CopyCheckedEntry(zip.GetEntry("assets/" + part.Asset)!, output, buffer);
                    mapping.Add(part.Asset, name);
                }
                part.Asset = name;
            }

            var backupDirectory = Directory.CreateDirectory(Path.Combine(Root, "backups"));
            WriteBackup(Path.Combine(backupDirectory.FullName, "恢复前-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".zip"));
            Data = restored;
            Save();
        }
        catch
        {
            Data = previous;
            foreach (var path in newCopies)
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }
    static readonly uint[] BackupCrcTable = Enumerable.Range(0, 256).Select(value => {
        uint crc = (uint)value;
        for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        return crc;
    }).ToArray();
    static void CopyCheckedEntry(ZipArchiveEntry entry, Stream output, byte[] buffer)
    {
        using var input = entry.Open();
        long totalRead = 0;
        uint crc = uint.MaxValue;
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            totalRead += count;
            if (totalRead > entry.Length) throw new InvalidDataException("备份文件长度不符：" + entry.FullName);
            foreach (byte value in buffer.AsSpan(0, count)) crc = BackupCrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
            output.Write(buffer, 0, count);
        }
        if (totalRead != entry.Length || ~crc != entry.Crc32) throw new InvalidDataException("备份文件校验失败：" + entry.FullName);
    }
    static Library Seed()
    {
        var lib = new Library();
        foreach (var name in new[] { "接待与需求", "产品与报价", "方案与案例", "执行与售后" }) lib.Categories.Add(new Category { Name = name });
        var examples = new[] { ("首次接待", "您好，很高兴为您服务！请问有什么可以帮您？",0), ("了解活动需求", "方便介绍一下活动时间、预计人数和活动形式吗？我会根据您的需求整理建议。",0), ("报价前确认", "为了提供准确报价，请先确认需要的功能和使用时长。确认后我会整理明细供您参考。",1), ("发送方案前说明", "我先为您整理适合的方案。您可以告诉我更关注的环节，我们再一起调整。",2), ("问题跟进", "收到，正在为您核实。方便提供出现问题的具体步骤和截图吗？",3), ("结束与回访", "感谢您的反馈！后续有任何问题，随时联系。",3) };
        foreach (var (title, content, cat) in examples) lib.Entries.Add(new Entry { Title = title, CategoryId = lib.Categories[cat].Id, Order = lib.Entries.Count, Favorite = lib.Entries.Count == 0, Parts = new() { new ContentPart { Text = content } } });
        return lib;
    }
}
