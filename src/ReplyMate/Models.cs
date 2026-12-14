using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;

namespace ReplyMate;
public sealed class Category
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新分类";
    public string? ParentId { get; set; }
    public string? GroupId { get; set; }
    public string? BackgroundColor { get; set; }
    public override string ToString() => Name;
}
public sealed class ContentPart
{
    public string Kind { get; set; } = "text";
    public string Text { get; set; } = "";
    public string Asset { get; set; } = "";
    public string Name { get; set; } = "";
    [JsonIgnore] public string Summary => Kind == "text" ? Text : (Kind == "image" ? "图片 · " : "文件 · ") + Name;
}
public static class ReplyTitleColors
{
    public static IReadOnlyList<(string Id, string Name, string Hex)> Options { get; } =
        Array.AsReadOnly(new[] {
            ("", "默认色", "#BD5506"), ("orange", "橙色", "#A84C10"),
            ("blue", "蓝色", "#1265AE"), ("pink", "亮粉", "#B928AE"), ("purple", "紫色", "#743CAB"),
            ("green", "绿色", "#2B721B"), ("rose", "玫红", "#AE3866"),
            ("teal", "青色", "#087A79"), ("brown", "棕色", "#88582D"), ("slate", "深灰", "#465563")
        });
    public static string Normalize(string? id) => Options.Any(o => o.Id == id) ? id! : "";
    public static string Hex(string? id) => Options.First(o => o.Id == Normalize(id)).Hex;
}
public sealed class Entry
{
    const int ListSummaryLimit = 180;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string CategoryId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TitleColor { get; set; }
    [JsonIgnore] public string TitleForeground => ReplyTitleColors.Hex(TitleColor);
    public string? Shortcut { get; set; }
    public string Tags { get; set; } = "";
    public bool Favorite { get; set; }
    public int Order { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public DateTime? UsedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public List<ContentPart> Parts { get; set; } = new();
    [JsonIgnore] public string DisplayTitle => (Favorite ? "★ " : "") + Title;
    [JsonIgnore] public string CategoryDisplay { get; set; } = "";
    [JsonIgnore] public string Summary => string.Join(" · ", Parts.Select(p => p.Summary)).Replace("\r", " ").Replace("\n", " ");
    [JsonIgnore]
    public string ListSummary
    {
        get
        {
            var preview = new StringBuilder(ListSummaryLimit + 1);
            for (int index = 0; index < Parts.Count; index++)
            {
                if (index > 0 && !AppendListSummary(preview, " · ")) break;
                if (!AppendListSummary(preview, Parts[index].Summary)) break;
            }
            return preview.ToString();
        }
    }
    [JsonIgnore] public string PlainText => string.Join(Environment.NewLine, Parts.Where(p => p.Kind == "text").Select(p => p.Text));
    static bool AppendListSummary(StringBuilder preview, ReadOnlySpan<char> remaining)
    {
        while (!remaining.IsEmpty)
        {
            int length = StringInfo.GetNextTextElementLength(remaining);
            if (length > ListSummaryLimit - preview.Length)
            {
                preview.Append('…');
                return false;
            }
            foreach (var character in remaining[..length])
                preview.Append(character is '\r' or '\n' ? ' ' : character);
            remaining = remaining[length..];
        }
        return true;
    }
    public override string ToString() => DisplayTitle;
}
public sealed class Preferences
{
    internal const string GreenTheme = "green";
    internal const string ClayGlassTheme = "clay-glass";
    internal static string NormalizeTheme(string? theme) => theme == ClayGlassTheme ? ClayGlassTheme : GreenTheme;
    public bool ShowSearchBox { get; set; } = true;
    public List<string> SearchHistory { get; set; } = new();
    public double CategoryRailHeight { get; set; } = 200;
    public string? DefaultCategoryId { get; set; }
    public string Theme { get; set; } = GreenTheme;
    public double Width { get; set; } = 390;
    public double Height { get; set; } = 760;
    public double Left { get; set; } = 100;
    public double Top { get; set; } = 100;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? WindowLeftPixels { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? WindowTopPixels { get; set; }
    [JsonIgnore]
    public System.Drawing.Point? WindowPositionPixels => WindowLeftPixels is int x && WindowTopPixels is int y ? new System.Drawing.Point(x, y) : null;
    public string Side { get; set; } = "right";
    public bool AutoAttach { get; set; }
    public bool DirectSend { get; set; }
    public string DoubleClickAction { get; set; } = "fill";
    public double FontSize { get; set; } = 13;
    public string ToggleHotkey { get; set; } = "Ctrl+Alt+K";
    public string SearchHotkey { get; set; } = "Ctrl+Alt+F";
}
public sealed class SpeechGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
}
public sealed class Library
{
    public int Version { get; set; } = 1;
    public List<SpeechGroup> Groups { get; set; } = new() { new SpeechGroup { Id = "default", Name = "默认" } };
    public List<Category> Categories { get; set; } = new();
    public List<Entry> Entries { get; set; } = new();
    public Preferences Settings { get; set; } = new();
}
