using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ReplyMate;
public partial class MainWindow : Window
{
    readonly LibraryStore store;
    readonly bool attachmentTrial;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly DispatcherTimer dingIntentTimer = new() { Interval = TimeSpan.FromMilliseconds(12) };
    readonly DraftClickIntent dingIntent = new();
    bool dingPreviousMouseDown;
    readonly List<Button> fillButtons = new();
    readonly DockWidthPreference dockWidth;
    readonly WindowHeightPreference windowHeight;
    readonly ComposerProbeTracker<AutomationElement> focusProbes = new(
        captured => Task.Run(() => DesktopLink.FocusedComposer(captured, allowPointerHint: captured.AppName != "钉钉")), TimeSpan.FromSeconds(2));
    TargetWindow? target;
    TargetWindow? focusWarningTarget;
    AutomationElement? composer;
    string? dingConversation;
    System.Windows.Rect dingComposerBounds = System.Windows.Rect.Empty;
    bool ready, collapsed, hiddenByTarget, busy, modal, showPreview;
    IntPtr handle;
    WeChatDraftQa? weChatQa;
    readonly bool portableWechatText;
    readonly WeChatQaGesture qaGesture = new();
    (int X, int Y, double Left, double Top)? lastNormalPosition;
    System.Drawing.Point? preDockPosition;
    string lastDeleted = "";
    bool restoringEntrySelection;
    Entry? Selected => EntryList.SelectedItem as Entry;
    string CurrentCategory => CategoryFilter.SelectedValue as string ?? "all";
    public MainWindow(LibraryStore store, bool enableWeChatQa = false, bool visibleDraftTrial = false, bool attachmentTrial = false, bool portableWechatText = false)
    {
        this.store = store; this.portableWechatText = portableWechatText; this.attachmentTrial = visibleDraftTrial && attachmentTrial; InitializeComponent();
        var s = store.Data.Settings; ThemeResources.ApplyMain(this, s.Theme); Width = s.Width; Height = s.Height; Left = s.Left; Top = s.Top; FontSize = s.FontSize;
        dockWidth = new DockWidthPreference(Width);
        windowHeight = new WindowHeightPreference(Height);
        AutoAttach.IsChecked = s.AutoAttach; RefreshCategories(); ready = true; SetupOptimizationInteractions(); Refresh();
        RootLayout.SizeChanged += (_, _) => UpdateDensity();
        SourceInitialized += (_, _) => { handle = new WindowInteropHelper(this).Handle; HwndSource.FromHwnd(handle)?.AddHook(WndProc); RegisterKeys(); if (enableWeChatQa || visibleDraftTrial || portableWechatText) { weChatQa = new WeChatDraftQa(handle, enableWeChatQa, portableWechatText); QaTextButton.Visibility = enableWeChatQa ? Visibility.Visible : Visibility.Collapsed; ConfirmTrialChat.Visibility = (visibleDraftTrial || portableWechatText) ? Visibility.Visible : Visibility.Collapsed; if (portableWechatText) { ConfirmTrialChat.Content = "确认微信草稿"; ConfirmTrialChat.ToolTip = "先打开微信文件传输助手并点击消息输入框，再点这里确认。只填文字，不发送。"; } } };
        timer.Tick += Tick;
        dingIntentTimer.Tick += (_,_) => ObserveDingClick();
        dingIntentTimer.Start();
        Loaded += RestoreWindowPosition;
        LocationChanged += (_, _) => RememberNormalPosition();
        Closing += (_, _) => SaveWindowSettings();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { FocusSearch(); e.Handled = true; } if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { Edit(null); e.Handled = true; } if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; } };
        // WPF resolves the attached ContextMenu before raising ContextMenuOpening.
        // Refresh the existing popup, rather than replacing it and leaving the first opening empty.
        EntryList.ContextMenu = ThemedMenu();
        if (enableWeChatQa || visibleDraftTrial || portableWechatText)
            EntryList.PreviewMouseLeftButtonDown += QaEntryPreviewMouseDown;
        EntryList.PreviewMouseRightButtonDown += (_, e) => SelectEntryMenuTarget(e.OriginalSource as DependencyObject);
        EntryList.ContextMenuOpening += (_, _) => BuildEntryMenu();
    }
    internal void SelectEntryMenuTarget(DependencyObject? source)
    {
        EntryList.SelectedItem = source == null ? null : (ItemsControl.ContainerFromElement(EntryList, source) as ListBoxItem)?.Content;
    }
    void RestoreWindowPosition(object sender, RoutedEventArgs e)
    {
        Loaded -= RestoreWindowPosition;
        FitFloatingWindow(store.Data.Settings.WindowPositionPixels);
        RememberNormalPosition();
        timer.Start();
    }
    void RememberNormalPosition()
    {
        if (!IsVisible || WindowState != WindowState.Normal || DesktopLink.IsIconic(handle) ||
            !DesktopLink.GetWindowRect(handle, out var bounds) || bounds.Width <= 0 || bounds.Height <= 0) return;
        lastNormalPosition = (bounds.Left, bounds.Top, Left, Top);
    }
    void SaveWindowSettings()
    {
        weChatQa?.Dispose();
        timer.Stop();
        dingIntentTimer.Stop();
        DesktopLink.UnregisterHotKey(handle, 1); DesktopLink.UnregisterHotKey(handle, 2);
        RememberNormalPosition();
        store.Change(d => {
            d.Settings.Width = dockWidth.Width;
            d.Settings.Height = windowHeight.Height;
            if (lastNormalPosition is not { } position) return;
            d.Settings.Left = position.Left;
            d.Settings.Top = position.Top;
            d.Settings.WindowLeftPixels = position.X;
            d.Settings.WindowTopPixels = position.Y;
        });
    }
    void Status(string text) => ShowActionNotice(text);
    void UpdateDensity()
    {
        PreviewScroll.MaxHeight = Math.Clamp(RootLayout.ActualHeight * .32, 90, 320);
        CategoryRail.MaxHeight = CategoryRail.Parent is ScrollViewer rail ? double.PositiveInfinity : 106;
        if (CategoryRail.Parent is ScrollViewer scroller) scroller.MaxHeight = Math.Min(store.Data.Settings.CategoryRailHeight,Math.Max(45,RootLayout.ActualHeight/3));
    }
    void ContentTab_Click(object sender, RoutedEventArgs e) =>
        TypeFilter.SelectedIndex = ReferenceEquals(sender, ImageTab) ? 1 : ReferenceEquals(sender, FileTab) ? 2 : 0;
    void SyncContentTabs()
    {
        if (TextTab == null || ImageTab == null || FileTab == null || TypeFilter == null) return;
        var active = TypeFilter.SelectedIndex == 1 ? ImageTab : TypeFilter.SelectedIndex == 2 ? FileTab : TextTab;
        foreach (var tab in new[] { TextTab, ImageTab, FileTab })
        {
            tab.Background = ReferenceEquals(tab,active) ? ThemeResources.BrushFor(this, "SelectedTabPaper") : Brushes.Transparent;
            tab.Foreground = ReferenceEquals(tab,active) ? ThemeResources.BrushFor(this, "SelectedTabInk") : ThemeResources.BrushFor(this, "BarInk");
        }
    }
    internal void SetPreviewVisible(bool visible)
    {
        StopHover();
        if (visible) CloseHistory();
        showPreview = visible && Selected != null;
        Preview();
    }
    void TargetsToggle_Click(object sender, RoutedEventArgs e) =>
        TargetBar.Visibility = TargetBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost=!Topmost;
        UpdateWindowToggles();
    }
    void Guard(Action action) { try { action(); } catch (Exception ex) { Status(ex.Message); MessageBox.Show(this, ex.Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Information); } }
    async Task GuardAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { Status("正在处理，请稍候…"); await action(); }
        catch (Exception ex) { Status(ex.Message); }
        finally { busy = false; }
    }
    void RefreshCategories(string? select = null)
    {
        ConfigureScopeControl();
        var id = select ?? CurrentCategory;
        var list = new List<Category> { new() { Id = "all", Name = "全部资料" }, new() { Id = "trash", Name = "回收站" } };
        var paths = store.CategoryPaths();
        list.AddRange(CurrentScopeCategories().Select(c => new Category { Id = c.Id, Name = paths[c.Id] }));
        CategoryFilter.ItemsSource = list; CategoryFilter.SelectedValue = list.Any(x => x.Id == id) ? id : "all";
        PopulateCategoryRail();
    }
    void PopulateCategoryRail()
    {
        CategoryRail.Children.Clear();
        var tabs = new[] { (Id: "all", Name: "全部") }.Concat(
            CurrentScopeCategories().Where(c => c.ParentId == null).Select(c => (c.Id, c.Name)));
        foreach (var (id, name) in tabs)
        {
            var tab = new ToggleButton
            {
                Style = (Style)FindResource("SidebarCategory"),
                Tag = id,
                ToolTip = name,
                Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            System.Windows.Automation.AutomationProperties.SetName(tab, name);
            tab.Click += (_, _) =>
            {
                CategoryFilter.SelectedValue = id;
                SyncCategoryRail(); // Clicking the selected toggle must not deselect it.
            };
            WireCategoryTab(tab,id); CategoryRail.Children.Add(tab);
        }
        var add = new Button { Style=(Style)FindResource("FlatButton"), Content="+", ToolTip="新增一级分类",
            Margin=new Thickness(0,0,3,3) };
        add.SetResourceReference(Control.BackgroundProperty, "CategoryFill");
        add.SetResourceReference(Control.ForegroundProperty, "CategoryInk");
        AutomationProperties.SetName(add,"新增一级分类");
        add.Click += (_,_) => NewCategoryUnder(null);
        CategoryRail.Children.Add(add);
        SyncCategoryRail();
    }
    void SyncCategoryRail()
    {
        if (CategoryRail == null || CategoryFilter == null) return;
        foreach (var tab in CategoryRail.Children.OfType<ToggleButton>())
            tab.IsChecked = Equals(tab.Tag, CurrentCategory);
    }
    void Refresh(string? selected = null, bool preservePreview = false)
    {
        if (!ready) return;
        StopHover(); var previous = Selected;
        var id = selected ?? previous?.Id;
        var type = (TypeFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        var entries = FilterScope(store.Query(CurrentCategory, type, SearchBox.Text)).ToList();
        var paths = store.CategoryPaths();
        foreach (var entry in entries) entry.CategoryDisplay = paths.GetValueOrDefault(entry.CategoryId, "未分类");
        restoringEntrySelection = true;
        try
        {
            EntryList.ItemsSource = ComposeVisibleEntries(entries);
            EntryList.SelectedItem = entries.FirstOrDefault(x => x.Id == id);
        }
        finally { restoringEntrySelection = false; }
        if (EntryList.SelectedItem != null) EntryList.ScrollIntoView(EntryList.SelectedItem);
        EmptyState.Visibility = EntryList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (previous?.Id != Selected?.Id) showPreview = false;
        if (!preservePreview || !ReferenceEquals(previous, Selected)) Preview();
    }
    void Preview()
    {
        var entry = Selected; PreviewBox.Visibility = entry == null || !showPreview ? Visibility.Collapsed : Visibility.Visible;
        PartsPreview.Children.Clear(); fillButtons.Clear();
        if (entry == null || !showPreview) { UpdateSendControl(entry); return; }
        PreviewTitle.Text = entry.Title;
        PreviewTitle.Background = SpeechTitleBrush.For(entry.TitleColor, false);
        PreviewTitle.Foreground = SpeechTitleBrush.For(entry.TitleColor, true);
        foreach (var part in entry.Parts)
        {
            if (part.Kind == "text")
            {
                PartsPreview.Children.Add(new TextBlock { Text = part.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,3,0,3) });
                if (entry.Parts.Count > 1)
                {
                    var actions = new WrapPanel();
                    var copy = new Button { Content = "复制这段文字", Padding = new Thickness(6,3,6,3), ToolTip = "只复制这一段，可手动粘贴到聊天框。" };
                    copy.Click += async (_, _) => await GuardAsync(async () => { await CopyPart(part); Status("这段文字已复制，可以粘贴到聊天框。"); });
                    actions.Children.Add(copy);
                    var fill = new Button { Content = "填入这段文字", Padding = new Thickness(6,3,6,3) };
                    fill.Click += async (_, _) => await UsePart(part, false);
                    actions.Children.Add(fill); fillButtons.Add(fill);
                    PartsPreview.Children.Add(actions);
                }
            }
            else
            {
                var row = new StackPanel();
                if (part.Kind == "image")
                {
                    try { var img = new Image { Source = LoadBitmap(store.AssetPath(part), 200), MaxHeight = 100, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand }; img.MouseLeftButtonDown += (_, _) => Guard(() => OpenAsset(part)); row.Children.Add(img); } catch { row.Children.Add(new TextBlock { Text = "图片缺失：" + part.Name }); }
                }
                row.Children.Add(new TextBlock { Text = (part.Kind == "image" ? "图片 · " : "文件 · ") + part.Name, TextTrimming = TextTrimming.CharacterEllipsis });
                var actions = new WrapPanel();
                foreach (var label in new[] { "复制", "填入", "打开", "位置" })
                {
                    var b = new Button { Content = label, Padding = new Thickness(6,3,6,3) };
                    b.Click += async (_, _) => { if (label == "填入") await UsePart(part, false); else await GuardAsync(async () => { if (label == "复制") { await CopyPart(part); Status("已复制" + (part.Kind == "image" ? "图片" : "文件本体") + "，可粘贴到聊天框。"); } else if (label == "打开") OpenAsset(part); else Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + store.AssetPath(part) + "\"") { UseShellExecute = true }); }); };
                    actions.Children.Add(b); if (label == "填入") fillButtons.Add(b);
                }
                var drag = new Button { Content = "按住拖出", Padding = new Thickness(6,3,6,3) };
                var gesture = new AttachmentDragGesture();
                drag.PreviewMouseLeftButtonDown += (_, e) => gesture.Press(e.GetPosition(drag));
                drag.PreviewMouseLeftButtonUp += (_, _) => gesture.Reset();
                drag.LostMouseCapture += (_, _) => gesture.Reset();
                drag.Unloaded += (_, _) => gesture.Reset();
                drag.AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) => { if (e.Key == Key.Escape) gesture.Reset(); }), true);
                drag.PreviewMouseMove += async (_, e) => {
                    if (busy || gesture.TryPrepare(e.GetPosition(drag), e.LeftButton == MouseButtonState.Pressed && drag.IsMouseCaptured) is not int request) return;
                    e.Handled = true;
                    await GuardAsync(async () => {
                        var path = await Task.Run(() => store.TransferAssetPath(part));
                        if (!gesture.TryStart(request, drag.IsLoaded && drag.IsMouseCaptured && Mouse.LeftButton == MouseButtonState.Pressed))
                        {
                            Status("已取消拖出。");
                            return;
                        }
                        drag.ReleaseMouseCapture();
                        var data = new DataObject(DataFormats.FileDrop, new[] { path });
                        var effect = DragDrop.DoDragDrop(drag, data, DragDropEffects.Copy);
                        Status((effect & DragDropEffects.Copy) != 0 ? "附件已拖出，请核对接收窗口。" : "已取消拖出。");
                    });
                };
                actions.Children.Add(drag); row.Children.Add(actions); PartsPreview.Children.Add(row);
            }
        }
        UpdateSendControl(entry);
    }
    void UpdateSendControl(Entry? entry)
    {
        bool enabled = store.Data.Settings.DirectSend;
        bool targetVerified = target != null && DesktopLink.CanDirectSend(target);
        bool copyOnly = DraftCompatibility.For(target?.AppName, composer != null) == DraftRoute.CopyOnly;
        bool canFillPart = DeliveryChecks.CanFillPart(entry, target != null, composer != null || copyOnly);
        bool canFillEntry = DeliveryChecks.CanFillEntry(entry, target != null, composer != null || copyOnly);
        PasteButton.Content = copyOnly ? "复制后粘贴" : "填入";
        PasteButton.IsEnabled = canFillEntry;
        PasteButton.ToolTip = FillTooltip(entry, true);
        foreach (var button in fillButtons)
        {
            // Each part already has an explicit copy control. Keep only one copy action
            // per part while its editor cannot be verified.
            button.Visibility = copyOnly ? Visibility.Collapsed : Visibility.Visible;
            button.IsEnabled = canFillPart; button.ToolTip = FillTooltip(entry, false);
            ToolTipService.SetShowOnDisabled(button, true);
        }
        SendButton.IsEnabled = enabled && entry != null && entry.DeletedAt == null && targetVerified;
        SendButton.ToolTip = !enabled ? "可在设置中开启；仅对已验收目标有效" : target == null ? "请先绑定目标；真实聊天软件通过验收前不可直接发送" : !targetVerified ? "“" + target.AppName + "”尚未通过直接发送验收，请使用“填入”后检查并手动发送" : entry?.DeletedAt != null ? "回收站资料不能发送" : "向本地测试会话填入文字并按 Enter";
    }
    string FillTooltip(Entry? entry, bool wholeEntry)
    {
        if (entry == null) return "请先选择一条资料。";
        if (entry.DeletedAt != null) return "回收站资料不能填入。";
        if (target == null) return "请先选择聊天窗口。";
        if (wholeEntry && !DeliveryChecks.CanFillEntry(entry, true, true)) return "组合资料请逐段操作。";
        if (DraftCompatibility.For(target.AppName, composer != null) == DraftRoute.CopyOnly)
            return "无法确认微信输入框，只复制所选内容；请在确认会话后手动粘贴。不会自动发送。";
        if (composer == null) return "请先点击目标聊天的输入框；也可复制文字后手动粘贴。";
        return "填入已识别的聊天输入框，不会发送。";
    }
    public static BitmapImage LoadBitmap(string path, int width = 0)
    {
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; if (width > 0) image.DecodePixelWidth = width; image.UriSource = new Uri(path); image.EndInit(); image.Freeze(); return image;
    }
    void OpenAsset(ContentPart part)
    {
        if (part.Kind == "image")
        {
            var w = new Window { Title = part.Name, Width = 760, Height = 580, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new ScrollViewer { Content = new Image { Source = LoadBitmap(store.AssetPath(part)), Stretch = Stretch.Uniform } } }; w.Show();
        }
        else Process.Start(new ProcessStartInfo(store.AssetPath(part)) { UseShellExecute = true });
    }
    async Task<uint> CopyPart(ContentPart part)
    {
        var data = new DataObject();
        if (part.Kind == "text") data.SetText(part.Text);
        else
        {
            if (part.Kind == "image") data.SetImage(LoadBitmap(store.AssetPath(part)));
            data.SetFileDropList(new StringCollection { store.TransferAssetPath(part) });
        }
        uint sequence = 0;
        await ClipboardAccess.Write(() =>
        {
            Clipboard.SetDataObject(data, true);
            sequence = ClipboardAccess.GetClipboardSequenceNumber();
        });
        return sequence;
    }
    void ObserveDingClick()
    {
        if (target?.AppName != "钉钉") return;
        var fg = DesktopLink.GetForegroundWindow();
        bool down = DesktopLink.KeyDown(1);
        var first = down && !dingPreviousMouseDown;
        dingPreviousMouseDown = down;
        if (fg == target.Handle)
        {
            if (DesktopLink.KeyDown(0x11) && DesktopLink.KeyDown(0x10) && DesktopLink.KeyDown(0x46))
                dingIntent.Clear();
            if (first && DesktopLink.TryCursorPoint(out var at))
            { dingConversation = null; dingIntent.Observe(at.X,at.Y,Environment.TickCount64); }
        }
        else if (fg != handle) dingIntent.Clear();
    }

    async Task UsePart(ContentPart part, bool send)
    {
        if (busy) return; busy = true;
        try
        {
            if (target == null) throw new InvalidOperationException("请先选择要吸附的聊天窗口。");
            var destination = target; var input = composer; var entryId = Selected?.Id;
            if (send) DesktopLink.EnsureDirectSendAllowed(destination);
            if (!send && DraftCompatibility.ExternalAttachmentCopyOnly(destination.AppName, part.Kind))
            {
                // Some clients may send rich clipboard data immediately. A caret
                // proves text focus, not that attachments will remain unsent.
                await CopyPart(part);
                Status(RecordCompletedUse(store, entryId, "附件已复制，未写入会话、未发送。"));
                return;
            }
            if (DraftCompatibility.For(destination.AppName, input != null, send) == DraftRoute.CopyOnly)
            {
                if (!DesktopLink.Alive(destination) || !DesktopLink.IsWindowVisible(destination.Handle) || DesktopLink.IsIconic(destination.Handle))
                    throw new InvalidOperationException("微信窗口当前不可用，请恢复原窗口后重试。");
                await CopyPart(part);
                Status(RecordCompletedUse(store, entryId, DraftCompatibility.CopiedStatus(part.Kind)));
                return;
            }
            if (input == null) throw new InvalidOperationException(ComposerBlockedStatus(destination.AppName));
            string? confirmedConversation = null;
            if (destination.AppName == "钉钉")
            {
                // Never activate a cached editor unless this attempt was initiated
                // by a fresh click in that exact, positively identified composer.
                var now = Environment.TickCount64;
                var bounds = dingComposerBounds;
                if (!bounds.IsEmpty && dingIntent.NeedsProof)
                    dingIntent.Confirm(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom,now);
                var intentState = dingIntent.DebugState;
                if (!dingIntent.Consume(now))
                    throw new InvalidOperationException("请先点击当前钉钉会话的消息输入框。未填入、未发送。" +
                        (weChatQa != null ? "（测试：" + intentState + "）" : ""));
                confirmedConversation = dingConversation;
                if (confirmedConversation == null)
                    try { confirmedConversation = await Task.Run(() => DesktopLink.DingTalkConversation(destination)).WaitAsync(TimeSpan.FromSeconds(2)); }
                    catch (TimeoutException) { }
                if (confirmedConversation == null)
                    throw new InvalidOperationException("无法核对钉钉会话。未填入、未发送。");
            }
            if (part.Kind != "text" && send) throw new InvalidOperationException("图片和文件先填入预览，再在聊天软件里确认发送。");
            Status("正在准备内容，请稍候…");
            bool verified = await DesktopLink.Paste(destination, input, handle,
                () => ReferenceEquals(target, destination), () => CopyPart(part), send, part.Kind == "text" ? part.Text : null, confirmedConversation);
            var outcome = send
                ? "已执行一次发送，请先在目标聊天核对结果，避免重复发送。"
                : verified
                    ? "已填入并核对文字，请检查后手动发送。"
                    : "已执行填入，但无法自动核对结果。请先查看聊天框，避免重复填入。";
            Status(RecordCompletedUse(store, entryId, outcome));
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { busy = false; }
    }
    internal static string RecordCompletedUse(LibraryStore library, string? entryId, string outcome) =>
        library.TryRecordUse(entryId) ? outcome : outcome + " 最近使用记录未保存。";
    async Task UseSelected(bool send)
    {
        if (Selected is not Entry e || e.DeletedAt != null) return;
        if (send && !store.Data.Settings.DirectSend) { Status("直接发送尚未开启。"); return; }
        if (e.Parts.Count == 1) { await UsePart(e.Parts[0], send); return; }
        if (e.Parts.All(x => x.Kind == "text")) { await UsePart(new ContentPart { Text = e.PlainText }, send); return; }
        Status("这是组合资料，请按内容顺序使用各段下方的按钮。");
    }
    async void Tick(object? sender, EventArgs e)
    {
        if (modal || busy || dockWidth.IsUserMovingOrSizing) return;
        var fg = DesktopLink.GetForegroundWindow();
        if (store.Data.Settings.AutoAttach && fg != handle)
        {
            var candidate = DesktopLink.Windows().FirstOrDefault(t => t.Handle == fg);
            if (candidate != null && candidate.Handle != target?.Handle) Bind(candidate);
        }
        if (target == null) return;
        if (!DesktopLink.Alive(target)) { Detach(); Status("原窗口已关闭，已解除吸附。可重新选择窗口。"); return; }
        if (DesktopLink.IsIconic(target.Handle) || !DesktopLink.IsWindowVisible(target.Handle))
        {
            SetComposer(null);
            if (IsVisible && !shownFromTrayWhileTargetHidden) { hiddenByTarget = true; Hide(); }
            return;
        }
        shownFromTrayWhileTargetHidden = false;
        RestoreHiddenByTarget();
        if (IsVisible) DesktopLink.Dock(this, target, store.Data.Settings.Side, collapsed, dockWidth.Width);
        if (fg != target.Handle) return;

        var captured = target;
        var result = await focusProbes.ObserveAsync(captured);
        if (result.State == ComposerProbeState.Waiting || !ReferenceEquals(target, captured) ||
            !timer.IsEnabled || busy || modal || dockWidth.IsUserMovingOrSizing ||
            !DesktopLink.IsWindowVisible(captured.Handle) || DesktopLink.IsIconic(captured.Handle) ||
            DesktopLink.GetForegroundWindow() != captured.Handle) return;

        var alreadyWarned = ReferenceEquals(focusWarningTarget, captured);
        if (result.State == ComposerProbeState.Unavailable)
        {
            if (alreadyWarned) return;
            focusWarningTarget = captured;
            SetComposer(null, "聊天输入框识别暂未响应，可以复制文字后手动粘贴。");
            return;
        }

        focusWarningTarget = null;
        if (captured.AppName == "钉钉")
        {
            if (result.Composer != null)
            {
                try
                {
                    var geometry = result.Composer.Current.BoundingRectangle;
                    dingComposerBounds = geometry;
                    if (dingIntent.CanConfirm(geometry.Left,geometry.Top,geometry.Right,geometry.Bottom,Environment.TickCount64))
                    {
                        var title = await Task.Run(() => DesktopLink.DingTalkConversation(captured)).WaitAsync(TimeSpan.FromSeconds(2));
                        if (ReferenceEquals(target,captured) && DesktopLink.GetForegroundWindow() == captured.Handle && title != null &&
                            dingIntent.Confirm(geometry.Left,geometry.Top,geometry.Right,geometry.Bottom,Environment.TickCount64))
                            dingConversation = title;
                    }
                }
                catch (Exception ex) when (ex is TimeoutException or ElementNotAvailableException or InvalidOperationException)
                { dingConversation = null; }
            }
            else
            {
                dingComposerBounds = System.Windows.Rect.Empty;
                if (dingIntent.IsConfirmed) { dingIntent.Clear(); dingConversation = null; }
            }
        }
        SetComposer(result.Composer, alreadyWarned && result.Composer == null ? UnrecognizedComposerStatus : null);
    }
    const string UnrecognizedComposerStatus = "未识别聊天输入框，请点击输入框后重试；也可复制文字手动粘贴。";
    internal static string ComposerBlockedStatus(string appName) => appName == "微信"
        ? "已贴靠微信，但未能确认输入框。未填入、未发送；可使用“复制文字”后手动粘贴。"
        : "未能确认当前聊天输入框。请先点消息输入框再重试，或复制文字后手动粘贴。";
    void SetComposer(AutomationElement? found, string? message = null)
    {
        bool same;
        try { same = composer == null ? found == null : found != null && Automation.Compare(composer, found); }
        catch { same = ReferenceEquals(composer, found); }
        if (!same)
        {
            composer = found;
            UpdateSendControl(Selected);
        }
        if (!same || message != null)
            Status(message ?? (found == null ? UnrecognizedComposerStatus : "已识别聊天输入框，可以填入；填入后请检查并手动发送。"));
    }
    void Bind(TargetWindow t, bool keepVerifiedQa = false)
    {
        if (!keepVerifiedQa && target != null && (target.Handle != t.Handle || target.ProcessId != t.ProcessId))
        { weChatQa?.Disarm(); qaGesture.Reset(); }
        if (target == null && DesktopLink.GetWindowRect(handle, out var freeBounds))
            preDockPosition = new System.Drawing.Point(freeBounds.Left, freeBounds.Top);
        dingIntent.Clear(); dingConversation = null; dingComposerBounds = System.Windows.Rect.Empty;
        target = t; composer = null; UpdateWindowToggles(); TargetLabel.Text = "已吸附 · " + t.AppName; TargetLabel.ToolTip = t.Title; DetachButton.IsEnabled = true;
        DesktopLink.Dock(this, t, store.Data.Settings.Side, collapsed, dockWidth.Width); Preview(); Status("已绑定“" + t.AppName + "”。先点击聊天输入框，再使用填入。");
    }
    void RestoreHiddenByTarget()
    {
        if (!hiddenByTarget) return;
        hiddenByTarget = false;
        bool showActivated = ShowActivated;
        ShowActivated = false;
        try { Show(); }
        finally { ShowActivated = showActivated; }
    }
    void Detach()
    {
        weChatQa?.Disarm(); qaGesture.Reset();
        dingIntent.Clear(); dingConversation = null; dingComposerBounds = System.Windows.Rect.Empty;
        target = null; composer = null; UpdateWindowToggles(); DetachButton.IsEnabled = false;
        TargetLabel.Text = "自由浮动 · 未绑定"; TargetLabel.ToolTip = null;
        RestoreHiddenByTarget();
        if (IsVisible) FitFloatingWindow(preDockPosition);
        preDockPosition = null;
        Preview();
    }
    void Bind_Click(object sender, RoutedEventArgs e)
    {
        modal = true; try { var dialog = new TargetDialog { Owner = this }; if (dialog.ShowDialog() == true && dialog.Selected != null) Bind(dialog.Selected); } finally { modal = false; }
    }
    void Detach_Click(object sender, RoutedEventArgs e) { AutoAttach.IsChecked = false; Detach(); Status("已解除吸附；选择聊天窗口并点击输入框后才能填入。"); }
    void AutoAttach_Changed(object sender, RoutedEventArgs e) { if (ready) Guard(() => store.Change(d => d.Settings.AutoAttach = AutoAttach.IsChecked == true)); }
    void Collapse_Click(object sender, RoutedEventArgs e)
    {
        collapsed = !collapsed; Body.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible; CollapseButton.Content = collapsed ? "\uE70D" : "\uE738"; CollapseButton.ToolTip = collapsed ? "展开" : "收起";
        if (target != null && DesktopLink.Alive(target) && DesktopLink.IsWindowVisible(target.Handle) && !DesktopLink.IsIconic(target.Handle)) DesktopLink.Dock(this, target, store.Data.Settings.Side, collapsed, dockWidth.Width);
        else FitFloatingWindow();
    }
    void FitFloatingWindow(System.Drawing.Point? savedPosition = null) =>
        DesktopLink.FitFloatingWindow(this, savedPosition,
            collapsed ? WindowHeightPreference.CollapsedHeight : windowHeight.Height,
            collapsed ? WindowHeightPreference.CollapsedHeight : WindowHeightPreference.ExpandedMinimum);
    void Search_Changed(object sender, TextChangedEventArgs e) { if (ready && SearchBox.Text.Length>0) CloseHistory(); Refresh(preservePreview: true); }
    void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        SyncCategoryRail();
        SyncContentTabs();
        Refresh();
    }
    void Entry_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!restoringEntrySelection) SetPreviewVisible(false);
    }
    async void ConfirmTrialChat_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (weChatQa == null || busy || modal || e.ClickCount != 1) return;
        var foreground = DesktopLink.GetForegroundWindow();
        var candidate = DesktopLink.Windows().FirstOrDefault(item => item.Handle == foreground && SupportsDraftConfirmation(item));
        if (candidate != null && weChatQa.Arm(candidate, requireVisibleCaret: true))
        {
            if (target?.Handle != candidate.Handle) Bind(candidate, keepVerifiedQa: true);
            Status(portableWechatText ? "微信草稿已确认。双击纯文字话术即可填入，不会发送。" : "试用会话已确认。重新点击输入框，再双击文字样例，不会发送。");
            return;
        }
        var chosen = target;
        if (!SupportsDraftConfirmation(chosen))
        {
            Status("请先贴靠微信或企微，打开本人的文件传输助手。");
            return;
        }
        busy = true;
        weChatQa.Disarm();
        try
        {
            Status("请在十秒内点击已贴靠会话的消息输入框。");
            var until = Environment.TickCount64 + 10_000;
            while (Environment.TickCount64 < until && ReferenceEquals(target, chosen) && IsVisible)
            {
                await Task.Delay(90);
                if (ReferenceEquals(target, chosen) && DesktopLink.GetForegroundWindow() == chosen!.Handle &&
                    weChatQa.Arm(chosen, requireVisibleCaret: true))
                {
                    Status(portableWechatText ? "微信草稿已确认。双击纯文字话术即可填入，不会发送。" : "试用会话已确认。重新点击输入框，再双击文字样例，不会发送。");
                    return;
                }
            }
            Status(weChatQa.ConfirmationFailure + "，未填入、未发送。");
        }
        finally { busy = false; }
    }
    bool SupportsDraftConfirmation(TargetWindow? t) => WeChatDraftQa.Supported(t) &&
        (!portableWechatText || t?.AppName == "微信");

    string? GuardedRowText(Entry? row)
    {
        if (!portableWechatText) return WeChatQaSamples.DoubleClickDraft(store.Data.Settings.DoubleClickAction,row);
        return target?.AppName == "微信" && composer == null && weChatQa?.IsArmed == true
            ? WeChatQaSamples.PreviewDraft(store.Data.Settings.DoubleClickAction,row) : null;
    }

    ContentPart? TrialAttachment(Entry? row) =>
        attachmentTrial && WeChatDraftQa.Supported(target) && row != null && row.DeletedAt == null &&
        store.Data.Settings.DoubleClickAction == "fill" && row.Parts.Count == 1 &&
        WeChatAttachmentTrial.FixtureHash(row.Parts[0]) != null ? row.Parts[0] : null;

    async void QaEntryPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (weChatQa == null || !WeChatDraftQa.Supported(target) ||
            e.OriginalSource is not DependencyObject hit ||
            ItemsControl.ContainerFromElement(EntryList, hit) is not ListBoxItem container ||
            container.Content is not Entry row)
        {
            qaGesture.Reset();
            return;
        }
        var text = GuardedRowText(row);
        var attachment = TrialAttachment(row);
        if (text == null && attachment == null) { qaGesture.Reset(); return; }
        // WPF ListBoxItem focuses itself on mouse-down by default, even if the native
        // window returned MA_NOACTIVATE. Consume the preview event before selection.
        e.Handled = true;
        if (!weChatQa.QaListGestureAllowed())
        {
            qaGesture.Reset();
            Status((weChatQa.GestureBlock ?? "输入框没有焦点") + "，未填入、未发送。");
            return;
        }
        if (qaGesture.Observe(row.Id, e.ClickCount))
        {
            if (attachment != null) await QaFillAttachment(attachment);
            else if (text != null) await QaFill(text, fromListGesture: true);
        }
    }
    async void Entry_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Double-clicking the scrollbar or empty list space must not use the old selection.
        var item = ItemsControl.ContainerFromElement(EntryList,e.OriginalSource as DependencyObject) as ListBoxItem;
        if (dragInProgress || item?.Content is not Entry entry || entry.Id != Selected?.Id) return;
        RememberCurrentSearch();
        if (weChatQa != null && WeChatDraftQa.Supported(target) &&
            (GuardedRowText(entry) != null || TrialAttachment(entry) != null)) return;
        if (store.Data.Settings.DoubleClickAction == "copy") await CopySelected();
        else if (store.Data.Settings.DoubleClickAction == "fill") await FillFromList();
        else SetPreviewVisible(true);
    }
    internal async Task FillFromList()
    {
        if (Selected is not Entry entry || entry.DeletedAt != null) return;
        if (target == null)
        {
            TargetBar.Visibility = Visibility.Visible;
            Status("先选择要贴靠的聊天窗口，再点它的消息输入框。");
            return;
        }
        if (!DeliveryChecks.CanFillEntry(entry, true, true))
        {
            SetPreviewVisible(true);
            Status(DraftCompatibility.For(target.AppName, composer != null) == DraftRoute.CopyOnly
                ? "这条资料含多种内容，请在预览逐段复制。未填入、未发送。"
                : "这条资料含多种内容，请按顺序从预览逐段填入。");
            return;
        }
        if (entry.Parts.Count == 1 && DraftCompatibility.ExternalAttachmentCopyOnly(target.AppName, entry.Parts[0].Kind))
        {
            await UsePart(entry.Parts[0], false);
            return;
        }
        if (DraftCompatibility.For(target.AppName, composer != null) == DraftRoute.Blocked)
        {
            Status(ComposerBlockedStatus(target.AppName));
            return;
        }
        await UseSelected(false);
    }
    void ClearSearch_Click(object sender, RoutedEventArgs e) => SearchBox.Clear();
    void New_Click(object sender, RoutedEventArgs e) => Edit(null);
    void Edit_Click(object sender, RoutedEventArgs e) { if (Selected != null) Edit(Selected); }
    void Edit(Entry? entry, bool insert = false, string? categoryOverride = null)
    {
        modal = true;
        try
        {
            var cat = categoryOverride ?? EnsureCategoryForNewEntry();
            var editor = new EntryEditor(store, insert ? null : entry, insert && entry != null ? entry.CategoryId : cat, insert ? entry?.Id : null) { Owner = this };
            editor.ShowDialog();
            if (editor.SavedId != null) ShowSavedEntry(editor.SavedId);
        }
        finally { modal = false; }
    }
    internal void ShowSavedEntry(string id)
    {
        var saved = store.Data.Entries.First(entry => entry.Id == id);
        SearchBox.Clear();
        TypeFilter.SelectedIndex = 0;
        GroupForCategory(saved.CategoryId); RefreshCategories(saved.CategoryId);
        Refresh(id);
        Status("");
    }
    async void Copy_Click(object sender, RoutedEventArgs e) => await CopySelected();
    Task CopySelected() => GuardAsync(async () => {
        if (Selected is not Entry entry) return;
        var text = entry.PlainText;
        if (text.Length == 0) { Status("该条目只有附件，请使用附件下方的复制按钮。"); return; }
        await ClipboardAccess.Write(() => Clipboard.SetText(text));
        Status(RecordCompletedUse(store, entry.Id, "文字已复制，可以粘贴到聊天框。"));
    });
    async void QaText_Click(object sender, RoutedEventArgs e) => await QaFill();
    async Task QaFill(string text = WeChatQaSamples.ButtonText, bool fromListGesture = false)
    {
        if (weChatQa == null || busy || modal) return;
        busy = true;
        try
        {
            bool attempted = await weChatQa.TryFill(text, fromListGesture);
            Status(attempted && weChatQa.UsedDirectInput ? "已尝试直接输入，未改剪贴板。请核对微信草稿，未发送。" :
                attempted ? "已尝试整段填入，请核对" + weChatQa.AppLabel + "草稿，未发送。" :
                weChatQa.ClipboardBlock == WeChatQaClipboard.PartialInput ? WeChatQaClipboard.PartialInput + "，未发送。" :
                (weChatQa.ClipboardBlock ?? "未核对到测试窗口和光标") + "，未填入、未发送。");
        }
        finally { busy = false; }
    }
    async Task QaFillAttachment(ContentPart part)
    {
        if (weChatQa == null || busy || modal) return;
        busy = true;
        try
        {
            var path = store.AssetPath(part);
            if (!WeChatAttachmentTrial.FixtureMatches(part, path))
            { Status("附件样本不符，未填入、未发送。"); return; }
            path = store.TransferAssetPath(part);
            if (!WeChatAttachmentTrial.FixtureMatches(part, path))
            { Status("附件副本不符，未填入、未发送。"); return; }
            var payload = new DataObject();
            if (part.Kind == "image") payload.SetImage(LoadBitmap(path));
            payload.SetFileDropList(new StringCollection { path });
            var ok = await weChatQa.TryFillAttachment(payload, fromListGesture: true);
            Status(ok ? "已尝试放入" + weChatQa.AppLabel + "附件草稿，请核对；未发送。" :
                (weChatQa.ClipboardBlock ?? "请确认已验收的微信版本、本人会话和新光标") + "，未填入、未发送。");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        { Status("附件准备失败，未填入、未发送。"); }
        finally { busy = false; }
    }
    async void Paste_Click(object sender, RoutedEventArgs e) => await UseSelected(false);
    async void Send_Click(object sender, RoutedEventArgs e) => await UseSelected(true);
    void Favorite_Click(object sender, RoutedEventArgs e) => Guard(() => { if (Selected is Entry entry) { store.Change(d => d.Entries.First(x => x.Id == entry.Id).Favorite = !entry.Favorite); Refresh(entry.Id); } });
    async void Quick_Click(object sender, RoutedEventArgs e) => await GuardAsync(async () => { await ClipboardAccess.Write(() => Clipboard.SetText(((Button)sender).Content.ToString()!)); Status("已复制“" + ((Button)sender).Content + "”。"); });
    internal void BuildEntryMenu()
    {
        var menu = EntryList.ContextMenu; menu.Items.Clear();
        if (EntryList.SelectedItem is SpeechGroupHeader group) { BuildSecondaryMenu(menu,group.Category); return; }
        if (Selected is not Entry entry)
        {
            AddMenu(menu,"新增话术",()=>Edit(null));
            AddMenu(menu,"新增二级分类",()=>{ var root=ChooseParentForNewCategory(); if(root!=null)NewCategoryUnder(root); },CurrentScopeCategories().Any(c=>c.ParentId==null));
            return;
        }
        if (entry.DeletedAt != null) { AddMenu(menu,"恢复这条资料",()=>{ store.RestoreEntry(entry.Id); Refresh(); }); return; }
        var fill = new MenuItem { Header = "发送到输入区（双击）" };
        fill.Click += async (_,_) => { RememberCurrentSearch(); await FillFromList(); }; menu.Items.Add(fill);
        var send = new MenuItem { Header = "直接发送", IsEnabled = SendButton.IsEnabled, ToolTip = "仅已验证的目标且手动启用后可用" };
        send.Click += async (_,_) => await UseSelected(true); menu.Items.Add(send);
        AddMenu(menu,"复制内容到剪贴板",()=>CopyMenuEntry(entry));
        AddMenu(menu,"新增话术",()=>Edit(null,categoryOverride:entry.CategoryId));
        AddMenu(menu,"插入一条话术",()=>Edit(entry,true), SearchBox.Text.Length==0);
        AddMenu(menu,"编辑",()=>Edit(entry));
        var colors=new MenuItem { Header="标题背景色" };
        void SetColor(string id) { store.Change(d=>d.Entries.First(x=>x.Id==entry.Id).TitleColor=id==""?null:id); Refresh(entry.Id); }
        foreach(var (id,name,_) in ReplyTitleColors.Options)
            AddMenu(colors,name,()=>SetColor(id));
        AddMenu(colors,"自定义颜色",()=>{ if (TitleColorDialog.Pick(this,entry.TitleColor) is string hex) SetColor(hex); });
        menu.Items.Add(colors);
        AddMenu(menu,"自定义快捷键",()=>EditEntryShortcut(entry));
        var order=new MenuItem { Header="排序" }; AddMenu(order,"上移",()=>Reorder(-1)); AddMenu(order,"下移",()=>Reorder(1)); menu.Items.Add(order);
        AddEntryDestinations(menu,entry,false); AddEntryDestinations(menu,entry,true);
        AddMenu(menu,"删除",()=>{ lastDeleted=entry.Id; store.MoveEntryToTrash(entry.Id); Refresh(); Status("已移入回收站。"); });
        AddMenu(menu,"如何批量操作？",()=>MessageBox.Show(this,"可在分类标签菜单复制或移动整个分组；单条话术支持拖动排序。","操作帮助"));
    }
    void Reorder(int delta)
    {
        if (Selected is not Entry entry) return;
        if (SearchBox.Text.Length > 0 || CurrentCategory is "recent" or "trash") { Status("请清空搜索，在普通分类中调整顺序。"); return; }
        var type = (TypeFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        if (store.ReorderEntry(entry.Id, CurrentCategory, type, SearchBox.Text, delta)) Refresh(entry.Id);
    }
    void Manage_Click(object sender, RoutedEventArgs e)
    {
        var menu = ThemedMenu();
        AddGroupChoices(menu);
        void Add(string label, Action action) { var item = new MenuItem { Header = label }; item.Click += (_, _) => Guard(action); menu.Items.Add(item); }
        Add("管理分类", () => { modal = true; try { new CategoryDialog(store) { Owner = this }.ShowDialog(); RefreshCategories(); Refresh(); } finally { modal = false; } });
        Add("导入文字表格（Excel / CSV）", ImportTextTable); Add("导出文字表格（CSV）", ExportCsv); Add("完整备份（包含附件）", Backup); Add("从完整备份恢复", Restore);
        Add("撤销最近一次删除", () => { var entry = store.Data.Entries.FirstOrDefault(x => x.Id == lastDeleted); if (entry != null) { store.RestoreEntry(entry.Id); Refresh(entry.Id); Status("已恢复。"); } });
        Add("打开资料保存位置", () => Process.Start(new ProcessStartInfo(store.Root) { UseShellExecute = true }));
        Add("打开本地测试会话", () => { var fixture = new TestChatWindow(); fixture.Show(); Bind(new TargetWindow(new WindowInteropHelper(fixture).Handle, Environment.ProcessId, "ReplyMate", fixture.Title, "本地测试窗口")); });
        menu.PlacementTarget = (Button)sender; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
    }
    void Backup()
    {
        var dialog = new SaveFileDialog { Filter = "完整备份 (*.zip)|*.zip", FileName = "话术备份-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".zip" };
        if (dialog.ShowDialog(this) == true) { store.Backup(dialog.FileName); Status("完整备份已保存（含所有附件）。"); }
    }
    void Restore()
    {
        var dialog = new OpenFileDialog { Filter = "完整备份 (*.zip)|*.zip" };
        if (dialog.ShowDialog(this) != true) return;
        using var source = new FileStream(dialog.FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(source, ZipArchiveMode.Read);
        var data = store.InspectBackup(zip);
        if (MessageBox.Show(this, "备份包含 " + data.Entries.Count + " 条资料、" + data.Categories.Count + " 个分类。\n恢复将替换当前资料库，替换前会自动备份现有资料。继续吗？", "恢复备份", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        store.Restore(zip); RefreshCategories(); Refresh(); Status("恢复完成。恢复前的资料保留在 backups 文件夹。"); RegisterKeys();
    }
    void ImportTextTable()
    {
        var dialog = new OpenFileDialog { Filter = "文字表格 (*.xlsx;*.csv)|*.xlsx;*.csv|Excel 工作簿 (*.xlsx)|*.xlsx|CSV 文字表格 (*.csv)|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        var preview = Path.GetExtension(dialog.FileName).ToLowerInvariant() switch
        {
            ".xlsx" => new CsvImportDialog(XlsxTextTransfer.ReadFirstVisibleSheet(dialog.FileName), store),
            ".csv" => new CsvImportDialog(File.ReadAllText(dialog.FileName), store),
            _ => throw new InvalidDataException("请选择 .xlsx 或 UTF-8 CSV 表格。旧 .xls 可以在 Excel 中另存为 .xlsx。")
        };
        preview.Owner = this;
        if (preview.ShowDialog() != true || preview.Result == null) return;
        var result = preview.Result;
        Directory.CreateDirectory(Path.Combine(store.Root, "backups")); store.Backup(Path.Combine(store.Root, "backups", "导入前-" + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".zip"));
        CsvTransfer.Import(result, store); RefreshCategories(); Refresh(); Status("已导入 " + result.Rows.Count + " 条文字资料。");
    }
    void ExportCsv()
    {
        var dialog = new SaveFileDialog { Filter = "CSV 文字表格 (*.csv)|*.csv", FileName = "个人话术.csv" }; if (dialog.ShowDialog(this) != true) return;
        File.WriteAllText(dialog.FileName, CsvTransfer.Export(store), new System.Text.UTF8Encoding(true)); Status("文字表格已导出；图片和文件请使用完整备份。");
    }
    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    void OpenSettings(string initialPage="常用设置")
    {
        modal = true; try { if (new SettingsDialog(store,()=>Guard(ImportTextTable),()=>Guard(ExportCsv),()=>Guard(Backup),()=>Guard(Restore),initialPage) { Owner = this }.ShowDialog() == true) { ThemeResources.ApplyMain(this, store.Data.Settings.Theme); SyncCategoryRail(); SyncContentTabs(); FontSize = store.Data.Settings.FontSize; AutoAttach.IsChecked = store.Data.Settings.AutoAttach; UpdateDensity(); UpdateSearchVisibility(); Preview(); Status("设置已保存。"); RegisterKeys(); } } finally { modal = false; }
    }
    void RegisterKeys()
    {
        if (handle == IntPtr.Zero) return;
        DesktopLink.UnregisterHotKey(handle, 1); DesktopLink.UnregisterHotKey(handle, 2);
        var keys = new[] { store.Data.Settings.ToggleHotkey, store.Data.Settings.SearchHotkey };
        var conflicts = new List<string>();
        for (var i = 0; i < keys.Length; i++) if (!DesktopLink.ParseHotkey(keys[i], out var m, out var k) || !DesktopLink.RegisterHotKey(handle, i+1, m,k)) conflicts.Add(keys[i]);
        ShortcutConflicts = conflicts.ToArray();
    }
    (double Width, double Height) CurrentWindowSize(IntPtr hwnd)
    {
        var dpi = DesktopLink.GetDpiForWindow(hwnd);
        return dpi > 0 && DesktopLink.GetWindowRect(hwnd, out var bounds)
            ? (bounds.Width * 96d / dpi, bounds.Height * 96d / dpi)
            : (ActualWidth, ActualHeight);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0231) // WM_ENTERSIZEMOVE
        {
            var size = CurrentWindowSize(hwnd);
            dockWidth.BeginUserMoveOrResize(size.Width);
            windowHeight.BeginUserMoveOrResize(size.Height);
        }
        else if (msg == 0x0214 && dockWidth.IsUserMovingOrSizing) // WM_SIZING
        {
            dockWidth.ObserveSizingEdge(wParam.ToInt32());
            windowHeight.ObserveSizingEdge(wParam.ToInt32());
        }
        else if (msg == 0x0232) // WM_EXITSIZEMOVE
        {
            var size = CurrentWindowSize(hwnd);
            dockWidth.EndUserMoveOrResize(size.Width);
            windowHeight.EndUserMoveOrResize(size.Height, collapsed);
        }
        // Do not activate the sidebar on the isolated QA action. All other controls keep their normal focus behavior.
        if (msg == 0x0021 && weChatQa != null && WeChatDraftQa.GetCursorPos(out var point))
        {
            if (ConfirmTrialChat.IsVisible)
            {
                var confirmPoint = ConfirmTrialChat.PointFromScreen(new System.Windows.Point(point.X,point.Y));
                if (confirmPoint.X >= 0 && confirmPoint.Y >= 0 &&
                    confirmPoint.X < ConfirmTrialChat.ActualWidth && confirmPoint.Y < ConfirmTrialChat.ActualHeight)
                { handled = true; return (IntPtr)3; }
            }
        }
        if (msg == 0x0021 && weChatQa?.ProtectMouseActivation() == true &&
            (QaTextButton.IsVisible || ConfirmTrialChat.IsVisible) && WeChatDraftQa.GetCursorPos(out var listCursor))
        {
            var local = QaTextButton.IsVisible ? QaTextButton.PointFromScreen(new System.Windows.Point(listCursor.X,listCursor.Y)) : default;
            bool qaButton = QaTextButton.IsVisible && local.X >= 0 && local.Y >= 0 && local.X < QaTextButton.ActualWidth && local.Y < QaTextButton.ActualHeight;
            var listPoint = EntryList.PointFromScreen(new System.Windows.Point(listCursor.X,listCursor.Y));
            var hit = listPoint.X >= 0 && listPoint.Y >= 0 && listPoint.X < EntryList.ActualWidth && listPoint.Y < EntryList.ActualHeight
                ? EntryList.InputHitTest(listPoint) as DependencyObject : null;
            var item = hit == null ? null : ItemsControl.ContainerFromElement(EntryList, hit) as ListBoxItem;
            bool qaRow = GuardedRowText(item?.Content as Entry) != null ||
                TrialAttachment(item?.Content as Entry) != null;
            if (qaButton || qaRow) { handled = true; return (IntPtr)3; }
        }
        if (msg == 0x0312 && weChatQa != null && wParam.ToInt32() == WeChatDraftQa.ArmKeyId)
        {
            handled = true;
            var foreground = DesktopLink.GetForegroundWindow();
            var candidate = DesktopLink.Windows().FirstOrDefault(item => item.Handle == foreground && WeChatDraftQa.Supported(item));
            bool ok = weChatQa.Arm(candidate);
            if (ok && candidate != null && target?.Handle != candidate.Handle) Bind(candidate, keepVerifiedQa: true);
            Status(ok ? "测试会话已确认。本次在同一会话内，点击输入框后即可双击话术。" : "未能确认本轮测试会话。");
            return IntPtr.Zero;
        }
        if (msg == 0x0312 && weChatQa != null && wParam.ToInt32() == WeChatDraftQa.CheckKeyId)
        { handled = true; _ = QaFill(); return IntPtr.Zero; }
        if (msg == 0x0312)
        {
            handled = true;
            if (wParam.ToInt32() == 1 && IsVisible && IsActive) Hide();
            else { hiddenByTarget = false; Show(); WindowState = WindowState.Normal; Activate(); if (wParam.ToInt32() == 2) { if (collapsed) Collapse_Click(this, new RoutedEventArgs()); FocusSearch(); SearchBox.SelectAll(); } }
        }
        return IntPtr.Zero;
    }
}
