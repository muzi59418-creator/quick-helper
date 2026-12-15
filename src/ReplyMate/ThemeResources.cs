using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;

namespace ReplyMate;

internal sealed partial record ThemeOption
{
    public BitmapImage Mark => ThemeResources.Scene(Id).Mark;
}

// Offline resource set. Only approved, art-only slices are embedded; UI stays live WPF.
internal static class ThemeResources
{
    internal const string ThemeKey = "QuickHelperThemeId";

    internal static Brush BrushFor(FrameworkElement target, string key) =>
        (Brush)target.FindResource(key);

    static SolidColorBrush Solid(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    static LinearGradientBrush Gradient(string a, string b, string c, bool vertical = false)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(vertical ? 0 : 1, 1) };
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(a), 0));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(b), .52));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c), 1));
        brush.Freeze();
        return brush;
    }

    internal static void ApplyMain(FrameworkElement target, string? theme)
    {
        string id = Preferences.NormalizeTheme(theme);
        // Only replace our overlay. Never discard dictionaries added by another feature.
        var merged = target.Resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
            if (merged[i].Contains(ThemeKey)) merged.RemoveAt(i);
        target.Resources[ThemeKey] = id;
        if (target is MainWindow main && Application.Current?.MainWindow == main)
            foreach (Window child in Application.Current.Windows)
                if (child is AppDialog && child.IsVisible && (child.Owner == main || child is TestChatWindow))
                    ApplyMain(child,id);
        var resources = Illustrated(id);
        resources[ThemeKey] = id;
        merged.Add(resources);
    }

    internal sealed record Artwork(BitmapImage Header, BitmapImage Footer, BitmapImage Mark);
    static readonly Dictionary<string,Artwork> scenes = new(StringComparer.Ordinal);

    // Resolve a preference through the allowlist before constructing any pack URI.
    // Cache only frozen art: changing the theme never re-reads user files or the network.
    internal static Artwork Scene(string? theme)
    {
        string id = Preferences.NormalizeTheme(theme);
        if (scenes.TryGetValue(id, out var cached)) return cached;
        BitmapImage Load(string part)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri($"pack://application:,,,/ReplyMate;component/Assets/Themes/{id}-{part}.png");
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        return scenes[id] = new Artwork(Load("top"),Load("base"),Load("mark"));
    }

    // Artwork belongs at the edges, not underneath speech text or data fields.
    // These opaque surface/ink pairs are shared by menus, dialogs and the sidebar.
    sealed record Finish(string Paper, string Wash, string Edge, string Ink, string Muted,
        string Accent, string Pressed, string Hover, string Selected, string Marker);

    static ResourceDictionary Illustrated(string theme)
    {
        var p = theme switch
        {
            Preferences.ForestTheme => new Finish("#FCFFFC","#F4FBF6","#C1DEC9","#1C342D","#52675D",
                "#24593E","#B7E3C7","#D7F0E0","#E7F6EF","#67B88D"),
            Preferences.SakuraTheme => new Finish("#FFFCFD","#FFF2F5","#EFC7D4","#39222E","#755362",
                "#853353","#FAC4D5","#FCDDE7","#FFE9F0","#D25680"),
            Preferences.WisteriaTheme => new Finish("#FEFCFF","#F6F0FE","#D7C8E9","#31243F","#655477",
                "#654283","#D9C1F4","#E9DCF8","#F0E6FD","#9570C0"),
            Preferences.CloudTheme => new Finish("#FBFDFF","#EEF6FF","#C5D9ED","#1C2C47","#4E617A",
                "#2D527F","#BFD8FC","#D7E9FF","#E5F1FF","#618AC6"),
            Preferences.AfternoonTheme => new Finish("#FFFDFA","#FCF3E9","#E3CFB6","#3C2D21","#6F5848",
                "#77431F","#EBC9A4","#F3E3CC","#FBECDC","#B77945"),
            Preferences.CatTheme => new Finish("#FFFDF9","#FFF3E3","#EECDA9","#3D2B25","#72574A",
                "#843F20","#FFD0A4","#FFE1C7","#FFEEDC","#D27941"),
            Preferences.GardenTheme => new Finish("#FFFDFD","#FFF2F2","#EBCAC2","#352D32","#6F565F",
                "#773250","#F7C4D0","#F9DBE1","#FDE9EB","#B95571"),
            Preferences.StarryTheme => new Finish("#FCFCFF","#F1F0FF","#CBCBEB","#1F2040","#585874",
                "#444683","#C7C4FC","#DEDEFC","#E9E8FF","#726EC6"),
            _ => throw new ArgumentOutOfRangeException(nameof(theme))
        };
        var scene = Scene(theme);
        var header = new ImageBrush(scene.Header) { AlignmentY=AlignmentY.Top, Stretch=Stretch.UniformToFill };
        // Keep the cat's face above the first category row. The remaining scenes
        // extend behind it; leave a lighter band exactly under the title controls.
        var mask = new LinearGradientBrush { StartPoint=new Point(0,0), EndPoint=new Point(0,1) };
        void Stop(byte opacity, double at) =>
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(opacity,0,0,0), at));
        if (theme==Preferences.CatTheme)
        {
            header.ViewportUnits=BrushMappingMode.Absolute;
            header.Viewport=new Rect(0,0,178,42);
            header.Stretch=Stretch.Uniform;
            mask.MappingMode=BrushMappingMode.Absolute;
            mask.EndPoint=new Point(178,0);
            Stop(170,0); Stop(140,.53); Stop(255,.64); Stop(255,.84); Stop(0,1);
        }
        else
        {
            byte band=(byte)(theme==Preferences.StarryTheme ? 80 : 130);
            Stop(255,0); Stop(band,.13); Stop(band,.38); Stop(255,.51); Stop(255,.79); Stop(0,1);
        }
        mask.Freeze();
        header.Freeze();
        var paper = Solid(p.Paper);
        var edge = Solid(p.Edge);
        var ink = Solid(p.Ink);
        var muted = Solid(p.Muted);
        var accent = Solid(p.Accent);
        var wash = Solid(p.Wash);
        var hover = Solid(p.Hover);
        return new ResourceDictionary
        {
            ["HeaderIllustration"] = header, ["HeaderMask"] = mask, ["FooterIllustration"] = scene.Footer,
            ["ErrorInk"] = Solid("#9B2337"),
            ["RootPaper"] = Gradient(p.Wash,p.Paper,p.Wash),
            ["PanelBar"] = Gradient(p.Paper,p.Wash,p.Selected,true), ["PanelEdge"] = edge,
            ["WindowInk"] = ink, ["BarInk"] = ink, ["BarHover"] = hover, ["BarHoverInk"] = accent,
            ["ScopeBar"] = wash, ["TargetPaper"] = paper,
            ["CategoryFill"] = Gradient("#FFFFFF",p.Paper,p.Wash,true), ["CategoryInk"] = ink,
            ["CategoryHover"] = hover, ["CategoryHoverInk"] = ink,
            ["CategorySelected"] = Gradient(p.Selected,p.Pressed,p.Pressed,true), ["CategorySelectedInk"] = ink,
            ["SelectedTabPaper"] = paper, ["SelectedTabInk"] = accent, ["SelectedScopeInk"] = accent,
            ["PrimaryFill"] = accent, ["PrimaryInk"] = Brushes.White,
            ["RowSurfaceBrush"] = Brushes.Transparent, ["ListPaper"] = paper,
            ["RowSelected"] = Solid(p.Selected), ["RowHover"] = hover, ["RowMarker"] = Solid(p.Marker),
            ["SubgroupPaper"] = wash, ["RowIcon"] = muted, ["RowInk"] = ink,
            ["TitleInk"] = theme==Preferences.ForestTheme ? Solid("#9A3C20") : accent,
            ["SpeechSummaryInk"] = muted, ["MutedInk"] = muted,
            ["MenuPaper"] = paper, ["MenuHover"] = hover, ["MenuEdge"] = edge, ["MenuAccent"] = accent,
            ["PreviewPaper"] = paper, ["PreviewEdge"] = edge, ["PreviewMetaInk"] = muted,
            ["SearchPaper"] = paper, ["SearchField"] = Brushes.Transparent, ["SearchGlyph"] = muted,
            ["SearchClear"] = accent, ["SearchHint"] = muted,
            ["ClayRadius"] = new CornerRadius(8), ["ClayStroke"] = new Thickness(1),
            ["ClayOutline"] = Solid("#E8FFFFFF"), ["ClayLift"] = CreateLift(p.Marker)
        };
    }

    static System.Windows.Media.Effects.DropShadowEffect CreateLift(string hex)
    {
        var effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = (Color)ColorConverter.ConvertFromString(hex),
            Direction = 270, ShadowDepth = 1.5, BlurRadius = 4, Opacity = .24
        };
        effect.Freeze();
        return effect;
    }
}
