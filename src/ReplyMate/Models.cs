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
    // v22 and earlier displayed each unannotated mixed-content part in a
    // separate paragraph. Zero is explicitly inline. More than one preserves
    // intervening empty lines.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? ParagraphBreaksBefore { get; set; }
    [JsonIgnore] internal int ParagraphsBefore => ParagraphBreaksBefore is >=0 and <=100 ? ParagraphBreaksBefore.Value : 1;
    [JsonIgnore] public string Summary => Kind == "text" ? Text : (Kind == "image" ? "图片 · " : "文件 · ") + Name;
}
public static class ReplyTitleColors
{
    // Stable IDs keep old libraries readable. Only the rainbow is offered for new selections.
    public static IReadOnlyList<(string Id, string Name, string Hex)> Options { get; } =
        Array.AsReadOnly(new[] {
            ("", "默认色", "#FFFFFF"), ("red", "红色", "#EF4444"), ("orange", "橙色", "#FF8938"),
            ("yellow", "黄色", "#FACC15"), ("green", "绿色", "#42BF26"), ("teal", "青色", "#00AFB4"),
            ("blue", "蓝色", "#168BF8"), ("purple", "紫色", "#AB60F5")
        });

    static readonly Dictionary<string,string> Backgrounds = new(StringComparer.Ordinal)
    {
        ["pink"] = "#EE67FA", ["rose"] = "#F27D92", ["brown"] = "#C99566", ["slate"] = "#5B6975"
    };
    static ReplyTitleColors()
    {
        foreach (var item in Options.Where(o => o.Id.Length != 0)) Backgrounds.Add(item.Id, item.Hex);
    }
    public static string Normalize(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        if (Backgrounds.ContainsKey(id)) return id;
        return id.Length == 7 && id[0] == '#' && id.Skip(1).All(char.IsAsciiHexDigit)
            ? id.ToUpperInvariant() : "";
    }
    public static string? BackgroundHex(string? id)
    {
        string color = Normalize(id);
        return color.Length == 0 ? null : color[0] == '#' ? color : Backgrounds[color];
    }
    internal static bool UseWhiteInk(string hex)
    {
        static double Linear(int channel)
        {
            var value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        var rgb = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var light = .2126 * Linear(rgb >> 16) + .7152 * Linear((rgb >> 8) & 255) + .0722 * Linear(rgb & 255);
        return light < .1791287847; // Higher contrast of white or black text on this background.
    }
    // The legacy detail view displays the title as ink on white, not on its colored badge.
    public static string Hex(string? id)
    {
        if (BackgroundHex(id) is not string hex) return "#BD5506";
        if (UseWhiteInk(hex)) return hex;
        var rgb = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return $"#{(rgb >> 16) / 2:X2}{((rgb >> 8) & 255) / 2:X2}{(rgb & 255) / 2:X2}";
    }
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
    [JsonIgnore] public bool IsNestedInList { get; set; }
    [JsonIgnore] public string CategoryDisplay { get; set; } = "";
    [JsonIgnore] public string Summary => string.Join(" · ", Parts.Select(p => p.Summary)).Replace("\r", " ").Replace("\n", " ");
    [JsonIgnore] public string ListSummary => RowSummary(false);
    [JsonIgnore] public string SearchSummary
    {
        get
        {
            var tokens = new List<string>();
            if (Parts.Any(p => p.Kind == "image")) tokens.Add("【图】");
            if (Parts.Any(p => p.Kind == "file")) tokens.Add("【本地文件】");
            tokens.AddRange(Parts.Where(p => p.Kind == "text" && !string.IsNullOrWhiteSpace(p.Text)).Select(p => p.Text.Trim()));
            var preview = new StringBuilder(ListSummaryLimit + 1);
            foreach (var token in tokens)
            {
                if (preview.Length > 0 && !AppendListSummary(preview, " ")) break;
                if (!AppendListSummary(preview, token)) break;
            }
            return preview.ToString();
        }
    }
    // Vector shapes remain stable on Windows even when optional icon fonts are missing.
    [JsonIgnore] public string SpeechIconGeometry => Parts.Any(p => p.Kind == "file")
        ? "M3,1 L9,1 L13,5 L13,15 L3,15 Z M9,1 L9,5 L13,5 M5,9 L11,9 M5,12 L11,12"
        : Parts.Any(p => p.Kind == "image")
            ? "M1,2 L15,2 L15,14 L1,14 Z M1,12 L5,8 L8,11 L11,7 L15,11 M5,5 L6,5"
            : "M8,4 C6,2 3,2 1,3 L1,13 C3,12 6,12 8,14 C10,12 13,12 15,13 L15,3 C13,2 10,2 8,4 Z M8,4 L8,14";
    [JsonIgnore] public string SearchGlyph => Parts.Any(p => p.Kind == "file") ? "\uE723"
        : Parts.Any(p => p.Kind == "image") ? "\uEB9F" : "\uE8A5";
    string RowSummary(bool inlineMarkers)
    {
        var preview = new StringBuilder(ListSummaryLimit + 1);
        for (int index = 0; index < Parts.Count; index++)
        {
            if (index > 0 && !AppendListSummary(preview, inlineMarkers ? " " : " · ")) break;
            var part = Parts[index];
            var caption = inlineMarkers ? part.Kind switch { "image" => "【图】", "file" => "【本地文件】", _ => part.Text } : part.Summary;
            if (!AppendListSummary(preview, caption)) break;
        }
        return preview.ToString();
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
internal sealed partial record ThemeOption(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed class Preferences : IJsonOnDeserializing
{
    internal const string ForestTheme = "forest-sprite";
    internal const string SakuraTheme = "cherry-story";
    internal const string WisteriaTheme = "wisteria";
    internal const string CloudTheme = "cloud-walk";
    internal const string AfternoonTheme = "afternoon";
    internal const string CatTheme = "cat-diary";
    internal const string GardenTheme = "garden-house";
    internal const string StarryTheme = "starry-dream";
    internal const string DefaultTheme = SakuraTheme;
    internal static IReadOnlyList<ThemeOption> Themes { get; } = Array.AsReadOnly(new ThemeOption[] {
        new(ForestTheme, "森林精灵"), new(SakuraTheme, "樱花物语"),
        new(WisteriaTheme, "紫藤花语"), new(CloudTheme, "云端漫步"),
        new(AfternoonTheme, "午后时光"), new(CatTheme, "猫咪日记"),
        new(GardenTheme, "花间小筑"), new(StarryTheme, "星月之梦")
    });

    // Missing themes in pre-theme libraries used to mean classic green.
    // New libraries start pink; no legacy id is offered as a second choice.
    void IJsonOnDeserializing.OnDeserializing() => Theme = ForestTheme;
    internal static string NormalizeTheme(string? theme) => theme switch
    {
        "green" or "matcha-window" => ForestTheme,
        "sakura-clay" => SakuraTheme,
        "clay-glass" => WisteriaTheme,
        "retro-radio" => AfternoonTheme,
        _ => Themes.FirstOrDefault(t => t.Id == theme)?.Id ?? ForestTheme
    };
    public bool ShowSearchBox { get; set; } = true;
    public List<string> SearchHistory { get; set; } = new();
    public double CategoryRailHeight { get; set; } = 200;
    public string? DefaultCategoryId { get; set; }
    public string Theme { get; set; } = DefaultTheme;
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
    // Older libraries enabled the supported clients together; preserve that selection.
    public bool AttachWeChat { get; set; } = true;
    public bool AttachWeCom { get; set; } = true;
    public bool AttachDingTalk { get; set; } = true;
    // Neither this obsolete self-helper flag nor the local test toggle authorizes an external provider.
    public bool SendToWeChatSelf { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool AllowVerifiedWeChatDirectSend { get; set; }
    public bool DirectSend { get; set; }
    // No inferred default or migration from old test-send settings.
    public string WeChatArrowShortcut { get; set; } = "off";
    public string DoubleClickAction { get; set; } = "fill";
    public double FontSize { get; set; } = 15;
    // Older installations persisted 13 even if no size was chosen. Keep the saved
    // value intact while allowing a later explicit choice of 13 to stick.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ExplicitFontSize { get; set; }
    [JsonIgnore] public double SidebarFontSize => !ExplicitFontSize && FontSize == 13 ? 15 : FontSize;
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
