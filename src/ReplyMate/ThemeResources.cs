using System;
using System.Windows;
using System.Windows.Media;

namespace ReplyMate;

// Glass is painted over the app's own pastel background, not captured from the desktop.
internal static class ThemeResources
{
    internal static Brush BrushFor(FrameworkElement target, string key) =>
        (Brush)target.FindResource(key);

    static SolidColorBrush Solid(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    static LinearGradientBrush Gradient(string a, string b, string c)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(a), 0));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(b), .52));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c), 1));
        brush.Freeze();
        return brush;
    }

    internal static void ApplyMain(FrameworkElement target, string? theme)
    {
        // Keep the original resources intact; resetting removes just this window's override.
        while (target.Resources.MergedDictionaries.Count > 1)
            target.Resources.MergedDictionaries.RemoveAt(target.Resources.MergedDictionaries.Count - 1);
        if (Preferences.NormalizeTheme(theme) != Preferences.ClayGlassTheme) return;
        var resources = new ResourceDictionary
        {
            ["PanelBar"] = Gradient("#EADFFF", "#E7EDFF", "#DDF6F1"),
            ["PanelEdge"] = Solid("#CDBBE6"),
            ["RootPaper"] = Gradient("#F3EEFF", "#F9F4FC", "#E6F5F1"),
            ["WindowInk"] = Solid("#312544"),
            ["BarInk"] = Solid("#493860"),
            ["BarHover"] = Solid("#E1D2F3"),
            ["BarHoverInk"] = Solid("#3D2857"),
            ["ScopeBar"] = Gradient("#F9F1FF", "#F7EDF9", "#E9F8F2"),
            ["TargetPaper"] = Solid("#BAFFFFFF"),
            ["CategoryFill"] = Gradient("#FFEDF9", "#F0E4FF", "#E8ECFF"),
            ["CategoryInk"] = Solid("#553A6C"),
            ["CategoryHover"] = Solid("#E8DAF9"),
            ["CategorySelected"] = Gradient("#D5C0EF", "#DCD1FF", "#D3E8FA"),
            ["SelectedTabPaper"] = Solid("#E9FFFFFF"),
            ["SelectedTabInk"] = Solid("#563477"),
            ["SelectedScopeInk"] = Solid("#49315F"),
            ["RowSurfaceBrush"] = Solid("#B5FFFFFF"),
            ["RowSelected"] = Gradient("#FFEDFA", "#EFE3FF", "#E3F5F1"),
            ["RowHover"] = Gradient("#FCE4F0", "#E3D5FA", "#CDEDE9"),
            ["SubgroupPaper"] = Gradient("#F6EFFF", "#EDE6FA", "#E3F1F1"),
            ["MenuPaper"] = Solid("#FCF9FF"),
            ["MenuHover"] = Solid("#EEE4FA"),
            ["MenuEdge"] = Solid("#D4C1E8"),
            ["MenuAccent"] = Solid("#623F85"),
            ["ListPaper"] = Brushes.Transparent,
            ["RowIcon"] = Solid("#67537D"),
            ["RowInk"] = Solid("#32263F"),
            ["MutedInk"] = Solid("#624E73"),
            ["PreviewPaper"] = Solid("#DBFFFFFF"),
            ["PreviewEdge"] = Solid("#D9CBEA"),
            ["PreviewMetaInk"] = Solid("#624E73"),
            ["SearchPaper"] = Solid("#BBFFFFFF"),
            ["SearchField"] = Brushes.Transparent,
            ["SearchGlyph"] = Solid("#67537D"),
            ["SearchClear"] = Solid("#58446E"),
            ["SearchHint"] = Solid("#68537C"),
            ["ClayRadius"] = new CornerRadius(8),
            ["ClayStroke"] = new Thickness(1),
            ["ClayOutline"] = Solid("#DAFFFFFF"),
            ["ClayLift"] = CreateLift(),
        };
        target.Resources.MergedDictionaries.Add(resources);
    }

    static System.Windows.Media.Effects.DropShadowEffect CreateLift()
    {
        var effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = (Color)ColorConverter.ConvertFromString("#8D73AD"),
            Direction = 270, ShadowDepth = 1.5, BlurRadius = 4, Opacity = .24
        };
        effect.Freeze();
        return effect;
    }
}
