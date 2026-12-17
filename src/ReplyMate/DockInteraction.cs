using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ReplyMate;

internal static class DockOptions
{
    internal static CheckBox Option(string caption, bool selected)
    {
        var box = new CheckBox { Content=caption, IsChecked=selected, Margin=new Thickness(20,9,4,4) };
        AutomationProperties.SetName(box,"吸附" + caption);
        return box;
    }

    internal static void Save(Preferences prefs, CheckBox master, CheckBox wechat, CheckBox wecom, CheckBox ding)
    {
        prefs.AutoAttach=master.IsChecked==true;
        prefs.AttachWeChat=wechat.IsChecked==true;
        prefs.AttachWeCom=!AppEdition.WeChatOnly && wecom.IsChecked==true;
        prefs.AttachDingTalk=!AppEdition.WeChatOnly && ding.IsChecked==true;
    }

    internal static bool Selected(Preferences prefs, TargetWindow? chat) =>
        chat != null && DesktopLink.EditionAllows(chat) && chat.AppName == DesktopLink.Label(chat.ProcessName) && chat.AppName switch
        {
            "微信" => prefs.AttachWeChat,
            "企业微信" => prefs.AttachWeCom,
            "钉钉" => prefs.AttachDingTalk,
            _ => false
        };

    internal static bool Enabled(Preferences prefs, TargetWindow? chat) =>
        prefs.AutoAttach && Selected(prefs,chat);

    internal static bool ShouldFollow(bool visible,bool hiddenByChat,bool minimized,bool busyOrDialog,
        Preferences prefs) => prefs.AutoAttach && (visible || hiddenByChat) && !minimized && !busyOrDialog;

    // A solid link and a split link with two fracture marks: legible even without colour.
    internal static System.Windows.Shapes.Path Symbol(Button owner,bool on)
    {
        var path = new System.Windows.Shapes.Path {
            Data=Geometry.Parse(on ?
                "M 11,7 L 14,4 A 4.25,4.25 0 0 1 20,10 L 16,14 A 4.25,4.25 0 0 1 10,14 M 13,17 L 10,20 A 4.25,4.25 0 0 1 4,14 L 8,10 A 4.25,4.25 0 0 1 14,10" :
                "M 13,6 L 15,4 A 3.55,3.55 0 0 1 20,9 L 18,11 M 11,18 L 9,20 A 3.55,3.55 0 0 1 4,15 L 6,13 M 6,5 L 9,8 M 15,16 L 18,19 M 5,9 L 3,9 M 19,15 L 21,15"),
            Height=19,Width=19,Stretch=Stretch.Uniform,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
            StrokeThickness=on ? 2.15 : 1.85,IsHitTestVisible=false
        };
        path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
            new System.Windows.Data.Binding("Foreground") { Source=owner });
        return path;
    }
}

internal enum WeChatFrameTransition { Unchanged, Suspended, Reopened }

// HWND and process can survive a tray close or minimize. Store only the
// binding reference whose native frame was actually observed unavailable.
internal sealed class WeChatFrameCycle
{
    TargetWindow? unavailable;

    internal WeChatFrameTransition Observe(TargetWindow? bound,bool available)
    {
        if (bound?.AppName!="微信") { unavailable=null; return WeChatFrameTransition.Unchanged; }
        if (!available)
        {
            if (ReferenceEquals(unavailable,bound)) return WeChatFrameTransition.Unchanged;
            unavailable=bound;
            return WeChatFrameTransition.Suspended;
        }
        bool reopened=ReferenceEquals(unavailable,bound);
        unavailable=null;
        return reopened ? WeChatFrameTransition.Reopened : WeChatFrameTransition.Unchanged;
    }
}

public partial class MainWindow
{
    void UpdateWindowToggles()
    {
        bool on=store.Data.Settings.AutoAttach;
        AttachToggleButton.Content=DockOptions.Symbol(AttachToggleButton,on);
        AttachToggleButton.ToolTip=on ? "关闭吸附" : "开启吸附";
        AutomationProperties.SetName(AttachToggleButton,on ? "吸附已开启，点击关闭" : "吸附已关闭，点击开启");
        PinButton.Content=Topmost?"\uE77A":"\uE718"; PinButton.ToolTip=Topmost?"取消置顶":"窗口置顶";
    }

    void AttachToggle_Click(object sender,RoutedEventArgs e)
    {
        if (busy || modal || dockWidth.IsUserMovingOrSizing) return;
        Guard(() => {
            var next=!store.Data.Settings.AutoAttach;
            store.Change(d => d.Settings.AutoAttach=next);
            ApplyDockSettings();
            if (!next) return;
            var prefs=store.Data.Settings;
            if (!prefs.AttachWeChat && (AppEdition.WeChatOnly || (!prefs.AttachWeCom && !prefs.AttachDingTalk)))
                OpenSettings("吸附设置");
            else if (IsVisible) FollowForeground(DesktopLink.GetForegroundWindow());
        });
    }

    void AttachSettings_Click(object sender,RoutedEventArgs e) => OpenSettings("吸附设置");

    void ApplyDockSettings()
    {
        TargetBar.Visibility=Visibility.Collapsed;
        if (target != null && (!store.Data.Settings.AutoAttach ||
            !DockOptions.Selected(store.Data.Settings,target) && DesktopLink.LocalChat(target)==null)) Detach();
        else UpdateWindowToggles();
    }

    readonly WeChatFrameCycle weChatFrameCycle=new();
    void ResetDockDraftRoute()
    {
        weChatQa?.EndBoundWindow();
        qaGesture.Reset();
        firstDraftReady=false;
        ordinaryArrow?.Cancel();
        quickSend.Cancel();
    }

    void RefreshWeChatDockLifetime()
    {
        var bound=target;
        var transition=weChatFrameCycle.Observe(bound,bound is {AppName:"微信"} && DesktopLink.VisibleBoundFrame(bound));
        if (transition==WeChatFrameTransition.Unchanged || bound==null) return;
        ResetDockDraftRoute();
        composer=null;
        focusWarningTarget=null;
        if (transition==WeChatFrameTransition.Reopened)
        {
            // Same HWND is a new route epoch. Outstanding UIA/media/arrow
            // work still holds the old reference and cannot revive it.
            target=bound with {};
        }
    }

    void FollowForeground(IntPtr foreground,bool weChatOnly=false)
    {
        var prefs=store.Data.Settings;
        if (foreground == handle || foreground == IntPtr.Zero ||
            !DockOptions.ShouldFollow(IsVisible,hiddenByTarget,WindowState==WindowState.Minimized,
                busy || modal || dockWidth.IsUserMovingOrSizing,prefs)) return;
        if (foreground == target?.Handle && DesktopLink.Alive(target) && DockOptions.Enabled(prefs,target)) return;
        if (DesktopLink.OtherWeChatWindow(target,foreground))
        {
            // Preserve the original main-window binding, never the input proof.
            // Closing the preview lets the next tick lift the panel at the main
            // window again; a fresh click in its composer is still required.
            DraftTrace.Mark(DraftEvent.BindingOtherWeChatWindow);
            weChatQa?.Disarm(); qaGesture.Reset(); quickSend.Cancel();
            SetComposer(null);
            return;
        }
        var current=DesktopLink.ForegroundChat(foreground);
        if (current == null || weChatOnly && current.AppName!="微信") return;
        if (DockOptions.Enabled(prefs,current)) Bind(current);
        else if (target != null && DesktopLink.Supported(target.ProcessName)) Detach();
    }

    // The first composer press after Alt+Tab can precede the 180 ms docking tick.
    // Reconcile it immediately, before the 16 ms caret sampler tests that click.
    TargetWindow? ObserveDockCandidate(IntPtr foreground,bool newPress)
    {
        RefreshWeChatDockLifetime();
        if (newPress && foreground != target?.Handle) FollowForeground(foreground);
        return IsVisible && WindowState != WindowState.Minimized && !modal && !busy ? target : null;
    }

    internal static ListBoxItem? RoutedRow(ListBox list, DependencyObject? source)
    {
        // A Run (nested title/summary) is a ContentElement, not a Visual.
        while (source is ContentElement element)
            source = ContentOperations.GetParent(element) ?? (element as FrameworkContentElement)?.Parent;
        return source == null ? null : ItemsControl.ContainerFromElement(list,source) as ListBoxItem;
    }

    internal static bool IsEntryFillZone(DependencyObject? source)
    {
        while (source is ContentElement element)
            source = ContentOperations.GetParent(element) ?? (element as FrameworkContentElement)?.Parent;
        for (; source is System.Windows.Media.Visual; source = VisualTreeHelper.GetParent(source))
            if (source is Border { Name: "EntryFillZone" }) return true;
        return false;
    }

    bool ProtectCategoryHit(System.Windows.Point screen)
    {
        if (!CategoryRail.IsVisible) return false;
        var source=CategoryRail.InputHitTest(CategoryRail.PointFromScreen(screen)) as DependencyObject;
        return FindVisualAncestor<ToggleButton>(source) is { Tag: string };
    }
}
