using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReplyMate;

// Every window is unshown. Use only the isolated synthetic self-test library, no chats or clipboard.
internal static class ThemeChecks
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void PreferencesRoundTrip(string root)
    {
        var store = new LibraryStore(Path.Combine(root,"theme-persistence"));
        Require(store.Data.Settings.Theme == Preferences.SakuraTheme &&
            JsonSerializer.Deserialize<Preferences>("{}")?.Theme == Preferences.ForestTheme,
            "新用户默认或旧版无主题资料库回退错误。");
        Require(Preferences.Themes.Select(t=>t.Id).Distinct().Count() == 8 &&
            Preferences.Themes.Select(t=>t.Name).SequenceEqual(new[] {"森林精灵","樱花物语","紫藤花语","云端漫步",
                "午后时光","猫咪日记","花间小筑","星月之梦"}), "插画主题选项错误。");
        var before = JsonSerializer.Serialize(store.Data.Entries);
        foreach (var (legacy,expected) in new[] {
            ("green",Preferences.ForestTheme), ("matcha-window",Preferences.ForestTheme),
            ("clay-glass",Preferences.WisteriaTheme), ("sakura-clay",Preferences.SakuraTheme),
            ("retro-radio",Preferences.AfternoonTheme), ("../unlisted.png",Preferences.ForestTheme) })
        {
            var old = LibraryStore.Clone(store.Data);
            old.Settings.Theme=legacy;
            old.Settings.FontSize=18;
            old.Settings.ShowSearchBox=false;
            File.WriteAllText(store.DataFile,JsonSerializer.Serialize(old));
            var migrated=new LibraryStore(store.Root);
            Require(migrated.Data.Settings.Theme==expected && migrated.Data.Settings.FontSize==18 &&
                !migrated.Data.Settings.ShowSearchBox && JsonSerializer.Serialize(migrated.Data.Entries)==before,
                "旧主题读取错误或改变了其他数据：" + legacy);
            migrated.Save();
            Require(new LibraryStore(store.Root).Data.Settings.Theme==expected,"迁移结果未保存。");
        }
        foreach (var option in Preferences.Themes)
        {
            store.Change(d=>d.Settings.Theme=option.Id);
            var loaded = new LibraryStore(store.Root);
            Require(loaded.Data.Settings.Theme == option.Id && JsonSerializer.Serialize(loaded.Data.Entries) == before,
                "手动切换主题后重开，主题或话术不正确：" + option.Name);
        }
    }

    static double Light(Color c)
    {
        static double Component(double v) => v <= .04045 ? v/12.92 : Math.Pow((v+.055)/1.055,2.4);
        return .2126*Component(c.R/255d) + .7152*Component(c.G/255d) + .0722*Component(c.B/255d);
    }

    internal static void Contrast()
    {
        var surface = new Border();
        var unrelated = new ResourceDictionary { ["NotTheme"] = "keep" };
        surface.Resources.MergedDictionaries.Add(unrelated);
        foreach (var option in Preferences.Themes)
        {
            ThemeResources.ApplyMain(surface,option.Id);
            Require(surface.Resources.MergedDictionaries.Count == 2 && Equals(surface.FindResource("NotTheme"),"keep"),
                "切换时移除了非主题资源或重复叠加主题。");
            foreach (var (text,background) in new[] {
                ("WindowInk","RootPaper"), ("BarInk","PanelBar"), ("CategoryInk","CategoryFill"),
                ("CategorySelectedInk","CategorySelected"), ("SelectedTabInk","SelectedTabPaper"),
                ("TitleInk","ListPaper"), ("TitleInk","RowHover"), ("TitleInk","RowSelected"),
                ("RowInk","ListPaper"), ("RowInk","RowSelected"), ("RowInk","RowHover"),
                ("SpeechSummaryInk","ListPaper"), ("SpeechSummaryInk","RowSelected"), ("SpeechSummaryInk","RowHover"),
                ("MenuAccent","MenuHover"), ("WindowInk","MenuPaper"), ("MutedInk","RootPaper"),
                ("SearchHint","SearchPaper"), ("PrimaryInk","PrimaryFill") })
            {
                var ink = ((SolidColorBrush)surface.FindResource(text)).Color;
                IEnumerable<Color> colors = surface.FindResource(background) switch
                {
                    SolidColorBrush solid => new[] { solid.Color },
                    GradientBrush gradient => gradient.GradientStops.Select(g=>g.Color),
                    _ => throw new InvalidOperationException("未检查对应底色。")
                };
                foreach (var paper in colors)
                {
                    double a=Light(ink)+.05, b=Light(paper)+.05;
                    Require(ink.A==255 && paper.A==255 && Math.Max(a,b)/Math.Min(a,b)>=4.5,
                        $"文字对比不足：{option.Name} {text}/{background}");
                }
            }
        }
    }

    static void Export(BitmapSource image,string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream=File.Create(path);
        encoder.Save(stream);
    }

    internal static void Preview(string root)
    {
        var store = new LibraryStore(Path.Combine(root,"theme-comparison"));
        store.Change(d=>{
            var sample = new[] {
                ("首次接待","您好，需要我帮您介绍一下活动流程吗？"), ("确认时间","请问活动时间定下来了吗？"),
                ("场地信息","场地确认后可以提前测试大屏。"), ("演示预约","今天下午方便看一遍操作吗？"),
                ("活动签到","打开活动页面后选择签到入场。"), ("节目投票","从节目单里选出最喜欢的节目。"),
                ("答题规则","答对一题得一分，先答完者优先。"), ("抽奖说明","请保管好您抽到的兑奖码。"),
                ("现场彩排","建议先用测试活动进行彩排。"), ("准备清单","演出前请检查音响和灯光。"),
                ("设计确认","请您确认这张主视觉的效果。"), ("资料核对","方便发一下活动名称吗？"),
                ("问题跟进","收到，我正在为您核对。"), ("活动回顾","照片整理好会发到活动相册中。"),
                ("结束回访","这次参加活动的体验怎么样？")
            };
            d.Entries=sample.Select((s,i)=>new Entry { Order=i, Title=s.Item1, CategoryId=d.Categories[i%4].Id,
                Parts=new(){ new() {Text=s.Item2} } }).ToList();
        });
        var app=Application.Current;
        var old=app.MainWindow;
        var shutdown=app.ShutdownMode;
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(store);
        app.MainWindow=window;
        try
        {
            const int w=390, h=600, gap=24, header=60, width=w*4+gap*5, height=2*(h+header)+gap;
            var comparison = new DrawingVisual();
            using (var dc = comparison.RenderOpen())
            {
                dc.DrawRectangle(Brushes.WhiteSmoke,null,new Rect(0,0,width,height));
                int column=0;
                window.EntryList.SelectedIndex=1;
                MenuItem[] Choices() => window.BuildMainMenu().Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"主题风格")).Items.OfType<MenuItem>().ToArray();
                Require(Choices().Select(m=>m.Header).SequenceEqual(Preferences.Themes.Select(t=>t.Name)), "主题菜单与设置项不一致。");
                foreach (var option in Preferences.Themes)
                {
                    Choices().Single(i=>Equals(i.Header,option.Name)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    var paper = window.FindResource("MenuPaper");
                    Require(Equals(Choices().Single(m=>m.IsChecked).Header,option.Name) &&
                        Equals(window.FindResource(ThemeResources.ThemeKey),option.Id) &&
                        Equals(window.BuildMainMenu().Background,paper) &&
                        Equals(window.CreateHoverCard(store.Data.Entries[0]).Background,paper),
                        "菜单未同步主题：" + option.Name);
                    var sub = new NewCategoryDialog(store.Data.Categories);
                    Require(Equals(sub.FindResource(ThemeResources.ThemeKey),option.Id), "无资料库参数的子窗口未继承主题。");
                    sub.Close();
                    var art=ThemeResources.Scene(option.Id);
                    Require(new[] { art.Header,art.Footer,art.Mark }.All(image=>image.IsFrozen &&
                        image.UriSource.Scheme=="pack" && image.PixelWidth>=50 && image.PixelHeight>=50 &&
                        image.UriSource.OriginalString.Contains("/Assets/Themes/"+option.Id+"-",StringComparison.Ordinal)) &&
                        ReferenceEquals(art.Mark,option.Mark) && window.SceneHeader.Background is ImageBrush brush &&
                        ReferenceEquals(art.Header,brush.ImageSource) && ReferenceEquals(art.Footer,window.SceneFooter.Source) &&
                        !window.SceneHeader.IsHitTestVisible && !window.SceneFooter.IsHitTestVisible,
                        "插画未随主题切换或拦截操作：" + option.Name);
                    var frame=window.RootLayout;
                    frame.Measure(new Size(w,h));
                    frame.Arrange(new Rect(0,0,w,h));
                    frame.UpdateLayout();
                    Require(window.TopToolbar.ActualHeight==42 && window.BottomToolbar.ActualHeight==42 &&
                        window.SceneHeader.ActualWidth>0 && window.SceneFooter.ActualWidth>0,
                        "装饰挤占了原有工具区：" + option.Name);
                    var active = window.CategoryRail.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()
                        .Single(b=>b.IsChecked==true);
                    Require(active.Content is TextBlock title && Equals(title.Foreground,window.FindResource("CategorySelectedInk")),
                        "选中分类的实际文字颜色不正确：" + option.Name);
                    var panel = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                    panel.Render(frame);
                    Export(panel,Path.Combine(root,"theme-"+option.Id+".png"));
                    var label = new FormattedText(option.Name,CultureInfo.GetCultureInfo("zh-CN"),
                        FlowDirection.LeftToRight,new Typeface(new FontFamily("Microsoft YaHei UI"),
                        FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal),18,ThemeResources.BrushFor(window,"MenuAccent"),1);
                    double x=gap+(column%4)*(gap+w), y=(column/4)*(header+h);
                    column++;
                    dc.DrawText(label,new Point(x+(w-label.Width)/2,y+17));
                    dc.DrawImage(panel,new Rect(x,y+header,w,h));
                    LayoutChecks.CheckDialog(new SettingsDialog(store,initialPage:"界面设置"),588,594,
                        Path.Combine(root,"theme-settings-"+option.Id+".png"),"保存设置");
                    LayoutChecks.CheckDialog(new EntryEditor(store,null,store.Data.Categories[0].Id),602,620,
                        Path.Combine(root,"theme-editor-"+option.Id+".png"),"确定");
                }
                Require(column==8,"缺少对照图。");
            }
            var board = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            board.Render(comparison);
            Export(board,Path.Combine(root,"theme-comparison.png"));
        }
        finally
        {
            app.MainWindow = old;
            window.Close();
            app.ShutdownMode = shutdown;
        }
    }
}
