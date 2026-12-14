using System;
using System.IO;
using System.Linq;

namespace ReplyMate;
internal static class QuickHelperPersistenceTests
{
    internal static void Run(string scratchRoot)
    {
        var directory = Path.Combine(scratchRoot, "group-order-test-" + Guid.NewGuid().ToString("N"));
        var store = new LibraryStore(directory);
        var a = new Category { Name = "test a", GroupId = "default" };
        var b = new Category { Name = "test b", GroupId = "default" };
        var child = new Category { Name = "test child", ParentId = a.Id };
        store.Change(d => d.Categories.AddRange(new[] { a, b, child }));
        void Need(bool ok) { if (!ok) throw new InvalidOperationException("QuickHelper persistence regression"); }
        Need(store.Data.Categories.Single(c => c.Id == child.Id).GroupId == "default");
        Need(store.ReorderCategory(b.Id, a.Id, false));
        var one = store.SaveEntry(new Entry { Title = "first", CategoryId = child.Id, Shortcut = "Ctrl+Alt+1",
            Parts = { new ContentPart { Text = "one" } } }, Array.Empty<Category>(), null);
        var two = store.SaveEntry(new Entry { Title = "second", CategoryId = child.Id,
            Parts = { new ContentPart { Text = "two" } } }, Array.Empty<Category>(), null);
        Need(store.ReorderEntry(two.Id, one.Id, false));
        Need(store.EntriesInCategory(a.Id).Select(e => e.Id).SequenceEqual(new[] { two.Id, one.Id }));
        var copy = store.CopyCategory(a.Id, null);
        Need(store.EntriesInCategory(copy).Count == 2 && store.EntriesInCategory(copy).All(e => e.Shortcut == null));
        store.MoveEntryToTrash(one.Id);
        var fallback = store.DeleteCategoryKeepingEntries(a.Id);
        var loaded = new LibraryStore(directory);
        Need(loaded.Data.Categories.FindIndex(c => c.Id == b.Id) < loaded.Data.Categories.FindIndex(c => c.Id == fallback));
        Need(loaded.Data.Entries.Single(e => e.Id == one.Id).DeletedAt != null &&
            loaded.Data.Entries.Single(e => e.Id == one.Id).CategoryId == fallback);
        Need(loaded.EntriesInCategory(fallback).Single().Id == two.Id);
        loaded.MoveCategoryToGroup(b.Id, null);
        Need(new LibraryStore(directory).Data.Categories.Single(c => c.Id == b.Id).GroupId == null);
    }
}