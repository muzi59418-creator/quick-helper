using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;

namespace ReplyMate;

// Confirmation never defaults to performing the action. Esc, the caption close
// button, Alt+F4 and an unconfirmed close all have the same negative result.
internal sealed class ThemedPrompt : AppDialog
{
    internal ThemedPrompt(Window? owner, string text, string title, string? confirm = null)
        : base(owner?.TryFindResource(ThemeResources.ThemeKey) as string)
    {
        if (owner?.IsVisible == true) Owner = owner;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Title = title;
        Width = 362;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = Owner == null;
        FontSize = 14;

        var panel = new StackPanel { Margin = new Thickness(18,18,18,14) };
        panel.Children.Add(new ScrollViewer {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 245, Focusable = false,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 23,
                Margin = new Thickness(3,0,3,0) }
        });
        var choices = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,18,0,0) };
        var safe = Ui.Button(confirm == null ? "知道了" : "取消", () => DialogResult = false, confirm == null);
        safe.MinWidth = 82;
        safe.IsCancel = safe.IsDefault = true;
        choices.Children.Add(safe);
        if (confirm != null)
        {
            var proceed = Ui.Button(confirm, () => DialogResult = true, true);
            proceed.MinWidth = 82;
            choices.Children.Add(proceed);
        }
        panel.Children.Add(choices);
        Content = panel;
        Loaded += (_,_) => safe.Focus();
    }

    internal static bool Confirm(Window owner, string text, string title, string confirm) =>
        new ThemedPrompt(owner,text,title,confirm).ShowDialog() == true;

    internal static void Notify(Window? owner, string text, string title = "回复小精灵")
    {
        owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        new ThemedPrompt(owner,text,title).ShowDialog();
    }
}

public partial class AppDialog
{
    // Dialogs with their own title bars (settings and the editor) keep them.
    // Other app windows use the same palette for the client and caption areas.
    protected override void OnSourceInitialized(EventArgs e)
    {
        if (WindowStyle != WindowStyle.None) ApplyDialogFrame();
        base.OnSourceInitialized(e);
    }

    internal void ApplyDialogFrame()
    {
        if (WindowChrome.GetWindowChrome(this) != null) return;
        UseLayoutRounding = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome {
            CaptionHeight = 34, GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ? 0 : 4)
        });
        Template = (ControlTemplate)FindResource("DialogFrame");
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_,_) => Close()));
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_,_) => WindowState = WindowState.Minimized));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_,_) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
    }
}
