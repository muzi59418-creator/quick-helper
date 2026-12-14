using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ReplyMate;

public partial class MainWindow
{
    readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    Forms.NotifyIcon? tray;
    Forms.ContextMenuStrip? trayCommands;
    Drawing.Icon? trayImage;
    bool shownFromTrayWhileTargetHidden;

    void SetupSidebarShell()
    {
        noticeTimer.Tick += (_,_) => ClearActionNotice();
        Loaded += (_,_) => {
            // Layout previews / self tests construct additional windows but must never own shell icons.
            if (tray != null || !IsVisible || Application.Current.MainWindow != this) return;
            try
            {
                trayImage = LoadTrayImage();
                trayCommands = BuildTrayCommands();
                tray = new Forms.NotifyIcon { Text="快捷小助手", Icon=trayImage, ContextMenuStrip=trayCommands };
                tray.MouseClick += (_,args) => {
                    if (args.Button == Forms.MouseButtons.Left) Dispatcher.InvokeAsync(ShowFromTray);
                };
                tray.Visible = true;
            }
            catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                DisposeTray();
                ShowActionNotice("任务栏图标暂不可用，请用快捷键唤起窗口。");
            }
        };
        Closed += (_,_) => { ClearActionNotice(); DisposeTray(); };
        PreviewKeyDown += (_,e) => {
            if (e.Key == Key.Escape && showPreview) { SetPreviewVisible(false); e.Handled = true; }
        };
        PreviewMouseDown += (_,e) => {
            if (showPreview && !EntryActionLayer.IsMouseOver) SetPreviewVisible(false);
        };
    }

    void CloseEntryActions_Click(object sender, RoutedEventArgs e) => SetPreviewVisible(false);
    void ActionBackdrop_Click(object sender, MouseButtonEventArgs e) { SetPreviewVisible(false); e.Handled = true; }

    // No persistent status strip. Transient, click-through guidance belongs only to the action in progress.
    internal void ShowActionNotice(string text)
    {
        if (text is "已保存到本机。" or "已保存在本机。" or "正在处理，请稍候…" or "")
        {
            ClearActionNotice();
            return;
        }
        if (text == UnrecognizedComposerStatus || text.StartsWith("已识别聊天输入框", StringComparison.Ordinal))
            return; // Passive focus probes must not overwrite draft confirmation or error messages.
        NoticeText.Text = text;
        ActionNotice.Visibility = Visibility.Visible;
        noticeTimer.Stop();
        noticeTimer.Interval = TimeSpan.FromSeconds(text.Contains("十秒", StringComparison.Ordinal) ? 10 : 4);
        noticeTimer.Start();
    }

    internal void ClearActionNotice()
    {
        noticeTimer.Stop();
        ActionNotice.Visibility = Visibility.Collapsed;
        NoticeText.Text = string.Empty;
    }

    // A ContextMenu is a separate popup tree. Refresh its own palette when reopening after a theme change.
    internal ContextMenu ThemedMenu()
    {
        var menu = new ContextMenu { Style=(Style)FindResource("SidebarMenu"), FontFamily=FontFamily };
        menu.Resources[typeof(MenuItem)] = (Style)FindResource("SidebarMenuItem");
        menu.Resources[typeof(Separator)] = (Style)FindResource("SidebarDivider");
        void UpdatePalette()
        {
            foreach (var key in new[] { "WindowInk", "MenuAccent", "MenuPaper", "MenuEdge", "MenuHover" })
                menu.Resources[key] = ThemeResources.BrushFor(this,key);
        }
        UpdatePalette();
        menu.Opened += (_,_) => { StopHover(); UpdatePalette(); };
        return menu;
    }

    internal static Drawing.Icon LoadTrayImage()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/ReplyMate;component/Assets/quick-helper.ico"))
            ?? throw new System.IO.FileNotFoundException("托盘图标缺失。");
        using var stream = resource.Stream;
        using var source = new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        return (Drawing.Icon)source.Clone();
    }

    AppDialog? ActiveDialog => OwnedWindows.OfType<AppDialog>().FirstOrDefault(w=>w.IsVisible);

    internal Forms.ContextMenuStrip BuildTrayCommands()
    {
        var commands = new Forms.ContextMenuStrip { ShowImageMargin=false };
        commands.Items.Add("打开快捷小助手",null,(_,_) => Dispatcher.InvokeAsync(ShowFromTray));
        commands.Items.Add(new Forms.ToolStripSeparator());
        var exit = commands.Items.Add("退出快捷小助手",null,(_,_) => Dispatcher.InvokeAsync(() => {
            if (!busy && !modal && ActiveDialog == null && tray != null) Close();
        }));
        commands.Opening += (_,_) => {
            exit.Enabled = !busy && !modal && ActiveDialog == null;
            commands.BackColor = TrayColor("MenuPaper");
            commands.ForeColor = TrayColor("WindowInk");
            commands.Renderer = new Forms.ToolStripProfessionalRenderer(new TrayColors(TrayColor("MenuHover"),TrayColor("MenuEdge"))) { RoundedEdges=false };
        };
        return commands;
    }

    Drawing.Color TrayColor(string name)
    {
        var c = ((SolidColorBrush)ThemeResources.BrushFor(this,name)).Color;
        return Drawing.Color.FromArgb(c.R,c.G,c.B);
    }

    sealed class TrayColors(Drawing.Color hover, Drawing.Color edge) : Forms.ProfessionalColorTable
    {
        public override Drawing.Color MenuItemSelected => hover;
        public override Drawing.Color MenuItemBorder => edge;
        public override Drawing.Color MenuBorder => edge;
        public override Drawing.Color SeparatorDark => edge;
    }

    void ShowFromTray()
    {
        if (tray == null) return;
        if (ActiveDialog is AppDialog child) { child.WindowState = WindowState.Normal; child.Activate(); return; }
        if (modal) return;
        shownFromTrayWhileTargetHidden = target != null &&
            (DesktopLink.IsIconic(target.Handle) || !DesktopLink.IsWindowVisible(target.Handle));
        hiddenByTarget = false;
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        if (collapsed) Collapse_Click(this,new RoutedEventArgs());
        Activate();
    }

    void DisposeTray()
    {
        if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        trayCommands?.Dispose(); trayCommands = null;
        trayImage?.Dispose(); trayImage = null;
    }
}
