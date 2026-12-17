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
    IListDraftGuard? listDraft;
    readonly bool portableWechatText;
    readonly WeChatQaGesture qaGesture = new();
    (int X, int Y, double Left, double Top)? lastNormalPosition;
    System.Drawing.Point? preDockPosition;
    string lastDeleted = "";
    bool restoringEntrySelection;
    Entry? Selected => ActiveEntryList.SelectedItem as Entry;
    string CurrentCategory => CategoryFilter.SelectedValue as string ?? "all";
    public MainWindow(LibraryStore store, bool enableWeChatQa = false, bool visibleDraftTrial = false, bool attachmentTrial = false, bool portableWechatText = false)
        : this(store,enableWeChatQa,visibleDraftTrial,attachmentTrial,portableWechatText,null)
    { }
    internal MainWindow(LibraryStore store,bool enableWeChatQa,bool visibleDraftTrial,bool attachmentTrial,bool portableWechatText,
        WeChatSendShortcut? trialShortcut)
    {
        enableLocalQaMenu = enableWeChatQa || visibleDraftTrial;
        this.store = store; this.portableWechatText = portableWechatText; this.attachmentTrial = visibleDraftTrial && attachmentTrial; InitializeComponent();
        var s = store.Data.Settings; ThemeResources.ApplyMain(this, s.Theme); Width = s.Width; Height = s.Height; Left = s.Left; Top = s.Top; FontSize = s.SidebarFontSize;
        dockWidth = new DockWidthPreference(Width);
        windowHeight = new WindowHeightPreference(Height);
        quickSend = new QuickSendGesture(() => target, () => store.Data, chat => chat.ComposerFocused, () => Environment.TickCount64, FileHelperGuard.VerifiedWindowsEndpoint);
        retainArrowTrialNotice=trialShortcut!=null;
        if (portableWechatText)
            ordinaryArrow=new(()=>trialShortcut ?? WeChatArrowTrial.Configured(store.Data.Settings.WeChatArrowShortcut),
                ()=>target,()=>store.Data,()=>Environment.TickCount64,()=>weChatQa,store.AssetPath,
                trialShortcut==null ? null : part=>PdfDraft.Prepare(store,part));
        // Handle the send affordance before row selection, dragging or the portable draft gesture.
        EntryList.PreviewMouseLeftButtonDown += QuickSendArrow_Down;
        EntryList.PreviewMouseLeftButtonUp += QuickSendArrow_Up;
        RefreshCategories(FirstRootCategoryId()); ready = true; SetupOptimizationInteractions();
        SetupSearchResults(enableWeChatQa || visibleDraftTrial || portableWechatText); Refresh();
        RootLayout.SizeChanged += (_, _) => UpdateDensity();
        SourceInitialized += (_, _) => { handle = new WindowInteropHelper(this).Handle; HwndSource.FromHwnd(handle)?.AddHook(WndProc); RegisterKeys(); if (enableWeChatQa || visibleDraftTrial || portableWechatText) { weChatQa = new WeChatDraftQa(handle, enableWeChatQa, portableWechatText, ObserveDockCandidate, useQaArrowClipboard:trialShortcut!=null,
            enableArrowHandoff:()=>trialShortcut!=null || WeChatArrowTrial.Configured(store.Data.Settings.WeChatArrowShortcut)!=null); weChatQa.FreshComposer+=FreshComposerObserved; listDraft=weChatQa; QaTextButton.Visibility = enableWeChatQa ? Visibility.Visible : Visibility.Collapsed; ConfirmTrialChat.Visibility = (visibleDraftTrial && !portableWechatText) ? Visibility.Visible : Visibility.Collapsed; } };
        timer.Tick += Tick;
        dingIntentTimer.Tick += (_,_) => ObserveDingClick();
        if (!AppEdition.WeChatOnly) dingIntentTimer.Start();
        Loaded += RestoreWindowPosition;
        LocationChanged += (_, _) => RememberNormalPosition();
        Closing += (_, e) =>
        {
            if (PreviewClipboard.Active(handle)) { e.Cancel = true; Status("正在保护剪贴板，请稍后关闭。"); return; }
            SaveWindowSettings();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { FocusSearch(); e.Handled = true; } if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { Edit(null); e.Handled = true; } if (!e.Handled && e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; } };
        // WPF resolves the attached ContextMenu before raising ContextMenuOpening.
        // Refresh the existing popup, rather than replacing it and leaving the first opening empty.
        EntryList.ContextMenu = ThemedMenu();
        if (enableWeChatQa || visibleDraftTrial || portableWechatText)
            EntryList.PreviewMouseLeftButtonDown += QaEntryPreviewMouseDown;
        if (portableWechatText)
        {
            PreviewKeyDown+=(_,_)=>listDraft?.CancelAppend();
            PreviewMouseWheel+=(_,_)=>listDraft?.CancelAppend();
            PreviewMouseUp+=(_,e)=>{
                if (e.ChangedButton==MouseButton.Left &&
                    RoutedRow(ActiveEntryList,e.OriginalSource as DependencyObject)?.Content is Entry row)
                    listDraft?.RowRelease(row.Id,e.Timestamp);
                else listDraft?.CancelAppend();
            };
            PreviewMouseDown+=(_,e)=>{
                if (e.ChangedButton!=MouseButton.Left || e.ClickCount is not (1 or 2) || busy || modal ||
                    dragInProgress || IsQuickSendArrow(e.OriginalSource) && !IsOrdinaryArrow ||
                    RoutedRow(ActiveEntryList,e.OriginalSource as DependencyObject)?.Content is not Entry valid ||
                    GuardedRowText(valid)==null && (!IsOrdinaryArrow || !IsQuickSendArrow(e.OriginalSource) ||
                        !WeChatArrowPayload.Eligible(valid,store.AssetPath)) || !store.Data.Entries.Contains(valid))
                    listDraft?.CancelAppend();
            };
        }
        EntryList.PreviewMouseRightButtonDown += (_, e) => SelectEntryMenuTarget(e.OriginalSource as DependencyObject);
        EntryList.ContextMenuOpening += (_, _) => BuildEntryMenu();
    }
    internal void SelectEntryMenuTarget(DependencyObject? source)
    {
        ActiveEntryList.SelectedItem = ItemAt(source);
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
        if (leavingAfterUpdate) return;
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
    void ContentTab_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, TextTab) && groupScope != null) SwitchSpeechGroup(null);
        TypeFilter.SelectedIndex = ReferenceEquals(sender, ImageTab) ? 1 : ReferenceEquals(sender, FileTab) ? 2 : 0;
    }
    void SyncContentTabs()
    {
        if (TextTab == null || ImageTab == null || FileTab == null || TypeFilter == null) return;
        var active = TypeFilter.SelectedIndex == 1 ? ImageTab : TypeFilter.SelectedIndex == 2 ? FileTab : groupScope == null ? TextTab : null;
        foreach (var tab in new[] { TextTab, ImageTab, FileTab })
            StyleSpeechTab(tab, ReferenceEquals(tab,active));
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
    void Guard(Action action) { try { action(); } catch (Exception ex) { Status(ex.Message); ThemedPrompt.Notify(this, ex.Message, "操作未完成"); } }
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
        CategoryFilter.ItemsSource = list; CategoryFilter.SelectedValue = list.Any(x => x.Id == id) ? id : FirstRootCategoryId();
        PopulateCategoryRail();
    }
    void PopulateCategoryRail()
    {
        CategoryRail.Children.Clear();
        var tabs = CurrentScopeCategories().Where(c => c.ParentId == null).Select(c => (c.Id, c.Name));
        foreach (var (id, name) in tabs)
        {
            var tab = new ToggleButton
            {
                Style = (Style)FindResource("SidebarCategory"),
                Focusable = false, // allow category switches without leaving a verified editor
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
        var add = new Button { Style=(Style)FindResource("FlatButton"), Content="＋分类", ToolTip="新增一级分类",
            FontSize=14, MinHeight=33, Margin=new Thickness(0,0,4,4) };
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
        StopHover(); var previous = EntryList.SelectedItem as Entry;
        var id = selected ?? previous?.Id;
        var type = (TypeFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        var entries = FilterScope(store.Query(CurrentCategory, type, "")).ToList();
        var paths = store.CategoryPaths();
        var nested = store.Data.Categories.Where(c => c.ParentId != null && c.ParentId == CurrentCategory)
            .Select(c => c.Id).ToHashSet();
        foreach (var entry in entries)
        {
            entry.CategoryDisplay = paths.GetValueOrDefault(entry.CategoryId, "未分类");
            entry.IsNestedInList = nested.Contains(entry.CategoryId);
        }
        restoringEntrySelection = true;
        try
        {
            EntryList.ItemsSource = ComposeVisibleEntries(entries);
            EntryList.SelectedItem = entries.FirstOrDefault(x => x.Id == id);
        }
        finally { restoringEntrySelection = false; }
        if (EntryList.SelectedItem != null) EntryList.ScrollIntoView(EntryList.SelectedItem);
        EmptyState.Text = CurrentCategory == "all" && !CurrentScopeCategories().Any()
            ? "点「＋分类」添加第一个分类" : "没有找到内容";
        EmptyState.Visibility = EntryList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ShowingResults) RefreshSearchResults(changed: false);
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
        PreviewTitle.Foreground = SpeechTitleBrush.For(entry.TitleColor, true, ThemeResources.BrushFor(this,"TitleInk"));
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
        SendButton.Visibility = targetVerified ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = enabled && entry != null && entry.DeletedAt == null && targetVerified;
        SendButton.ToolTip = !enabled ? "仅限本地测试会话，请先在常用设置中开启。" : "发送本条纯文字到本地测试会话。";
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
            var w = new AppDialog(store.Data.Settings.Theme) { Title = part.Name, Width = 760, Height = 580, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new ScrollViewer { Content = new Image { Source = LoadBitmap(store.AssetPath(part)), Stretch = Stretch.Uniform } } }; w.Show();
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
                Status("当前聊天窗口尚不支持安全填入附件。未改剪贴板、未填入、未发送。可手动拖入附件。");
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
        // Revoke a closed/minimized WeChat route even while a previous
        // clipboard or attachment operation is awaiting completion.
        RefreshWeChatDockLifetime();
        if (modal || busy || dockWidth.IsUserMovingOrSizing) return;
        var fg = DesktopLink.GetForegroundWindow();
        if (!IsVisible && !hiddenByTarget || WindowState == WindowState.Minimized) return;
        FollowForeground(fg);
        if (target == null) return;
        if (!DesktopLink.Alive(target)) { Detach(); Status("原窗口已关闭，已解除吸附。可重新选择窗口。"); return; }
        if (DesktopLink.IsIconic(target.Handle) || !DesktopLink.IsWindowVisible(target.Handle))
        {
            SetComposer(null);
            if (IsVisible && !shownFromTrayWhileTargetHidden) { hiddenByTarget = true; Hide(); }
            return;
        }
        // A background restore can precede activation or leave another app in front.
        // Show() raises even with ShowActivated=false. Defer only an automatic reveal;
        // an explicit tray restore clears hiddenByTarget independently.
        if (hiddenByTarget && (fg != target.Handle || DesktopLink.GetForegroundWindow() != target.Handle)) return;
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
        if (!DesktopLink.EditionAllows(t)) return;
        if (!keepVerifiedQa && target != null && (target.Handle != t.Handle || target.ProcessId != t.ProcessId))
        { DraftTrace.Mark(DraftEvent.BindingDifferentDock); ResetDockDraftRoute(); }
        if (target == null && DesktopLink.GetWindowRect(handle, out var freeBounds))
            preDockPosition = new System.Drawing.Point(freeBounds.Left, freeBounds.Top);
        dingIntent.Clear(); dingConversation = null; dingComposerBounds = System.Windows.Rect.Empty;
        quickSend.Cancel();
        target = t; composer = null; focusWarningTarget = null;
        weChatFrameCycle.Observe(t,true);
        TargetBar.Visibility = Visibility.Collapsed;
        UpdateWindowToggles();
        DesktopLink.Dock(this, t, store.Data.Settings.Side, collapsed, dockWidth.Width);
        Preview();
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
        DraftTrace.Mark(DraftEvent.BindingDetached);
        ResetDockDraftRoute();
        weChatFrameCycle.Observe(null,false);
        dingIntent.Clear(); dingConversation = null; dingComposerBounds = System.Windows.Rect.Empty;
        quickSend.Cancel();
        target = null; composer = null; focusWarningTarget = null; UpdateWindowToggles();
        RestoreHiddenByTarget();
        if (IsVisible) FitFloatingWindow(preDockPosition);
        preDockPosition = null;
        Preview();
    }
    void Bind_Click(object sender, RoutedEventArgs e)
    {
        modal = true;
        try
        {
            var dialog = new TargetDialog(store.Data.Settings) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Selected is not TargetWindow chosen || !DesktopLink.Alive(chosen)) return;
            if (DesktopLink.LocalChat(chosen) == null && !DockOptions.Selected(store.Data.Settings,chosen))
            { Status("请先在吸附设置中勾选对应的聊天软件。"); return; }
            Guard(() => {
                if (!store.Data.Settings.AutoAttach) store.Change(d=>d.Settings.AutoAttach=true);
                Bind(chosen);
            });
        }
        finally { modal = false; }
    }
    void Collapse_Click(object sender, RoutedEventArgs e)
    {
        collapsed = !collapsed; Body.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (target != null && DesktopLink.Alive(target) && DesktopLink.IsWindowVisible(target.Handle) && !DesktopLink.IsIconic(target.Handle)) DesktopLink.Dock(this, target, store.Data.Settings.Side, collapsed, dockWidth.Width);
        else FitFloatingWindow();
    }
    void FitFloatingWindow(System.Drawing.Point? savedPosition = null) =>
        DesktopLink.FitFloatingWindow(this, savedPosition,
            collapsed ? WindowHeightPreference.CollapsedHeight : windowHeight.Height,
            collapsed ? WindowHeightPreference.CollapsedHeight : WindowHeightPreference.ExpandedMinimum);
    void Search_Changed(object sender, TextChangedEventArgs e) => RefreshSearchResults(changed: true);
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
            Status(AppEdition.WeChatOnly ? "请先贴靠微信，打开本人的文件传输助手。" : "请先贴靠微信或企微，打开本人的文件传输助手。");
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
        return target?.AppName == "微信" && (composer == null || quickSend.HasVerifiedCompose(target))
            ? WeChatQaSamples.PreviewDraft(store.Data.Settings.DoubleClickAction,row) : null;
    }

    ContentPart? TrialAttachment(Entry? row) =>
        attachmentTrial && WeChatDraftQa.Supported(target) && row != null && row.DeletedAt == null &&
        store.Data.Settings.DoubleClickAction == "fill" && row.Parts.Count == 1 &&
        WeChatAttachmentTrial.FixtureHash(row.Parts[0]) != null ? row.Parts[0] : null;

    const string RetryNotice=WeChatDraftQa.RetryHint + "，未填入、未发送。\n请检查当前聊天是否可编辑，再双击话术。";
    internal void FreshComposerObserved(TargetWindow owner)
    {
        // Update only this still-visible failure. Never extend its lifetime,
        // queue a previous phrase, or overwrite an unrelated action.
        if (portableWechatText && ReferenceEquals(target,owner) && !busy && !modal &&
            ActionNotice.Visibility==Visibility.Visible && NoticeText.Text==RetryNotice)
            NoticeText.Text="已识别这次点击，请重新双击要填入的话术。";
    }
    bool firstDraftReady;
    long firstDraftEpoch;
    async void QaEntryPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var container=RoutedRow(sender as ListBox ?? ActiveEntryList,e.OriginalSource as DependencyObject);
        if (listDraft == null || !WeChatDraftQa.Supported(target) || container?.Content is not Entry row || !IsEntryFillZone(e.OriginalSource as DependencyObject))
        {
            qaGesture.Reset();
            // The drag handler has already remembered this header; mouse-up still
            // expands it. Prevent ListBoxItem.Focus() on the down event, otherwise
            // browsing a nested category consumes WeChat's one-second return grace.
            if (container?.Content is SpeechGroupHeader && listDraft?.ProtectMouseActivation() == true)
                e.Handled=true;
            return;
        }
        var text = GuardedRowText(row);
        var attachment = TrialAttachment(row);
        bool mixed=SupportsMixedGesture(row);
        if (text == null && attachment == null && !mixed) { DraftTrace.Mark(DraftEvent.FallbackRoute); qaGesture.Reset(); return; }
        // WPF ListBoxItem focuses itself on mouse-down by default, even if the native
        // window returned MA_NOACTIVATE. Consume the preview event before selection.
        e.Handled = true;
        if (busy || modal || dragInProgress || IsQuickSendArrow(e.OriginalSource) ||
            !store.Data.Entries.Contains(row) || row.DeletedAt != null) { qaGesture.Reset(); return; }
        // Preserve both focus checks, but a single press is NOT a failed draft.
        // Pair the real row first; ignore duplicate second events and triple clicks.
        if (!ReferenceEquals(sender,ActiveEntryList)) { qaGesture.Reset(); return; }
        if (e.ClickCount==1)
        {
            DraftTrace.Mark(row.IsNestedInList ? DraftEvent.FirstNested : DraftEvent.FirstDirect);
            firstDraftReady=listDraft.QaFirstClickAllowed();
            DraftTrace.Mark(firstDraftReady ? DraftEvent.ForegroundPairFirstReady : DraftEvent.ForegroundPairFirstDenied);
            WeChatArrowTrace.Mark(firstDraftReady ? ArrowStage.DoubleClickFirstReady : ArrowStage.DoubleClickFirstBlocked);
            firstDraftEpoch=listDraft.GestureEpoch;
            if (firstDraftReady) listDraft.RowPress(row.Id,e.Timestamp);
        }
        if (!qaGesture.Observe(row.Id,e.ClickCount))
        {
            if (e.ClickCount!=1) listDraft.CancelAppend();
            return;
        }
        // Always recheck. A stale first failure must neither mask the current
        // reason nor authorize the second press under different evidence.
        DraftTrace.Mark(DraftEvent.Second);
        var currentReady=listDraft.QaSecondClickAllowed(row.Id,e.Timestamp);
        DraftTrace.Mark(currentReady ? DraftEvent.ForegroundPairSecondReady : DraftEvent.ForegroundPairSecondDenied);
        if (!firstDraftReady || !currentReady || firstDraftEpoch!=listDraft.GestureEpoch)
        {
            WeChatArrowTrace.Mark(ArrowStage.DoubleClickSecondBlocked);
            listDraft.CancelAppend();
            if (firstDraftReady!=currentReady || firstDraftEpoch!=listDraft.GestureEpoch)
                DraftTrace.Mark(DraftEvent.PairChanged);
            var reason=currentReady ? "双击期间输入框状态已变化，请重新点击消息输入框" :
                listDraft.GestureBlock ?? "输入框没有焦点";
            Status(portableWechatText && reason==WeChatDraftQa.RetryHint ? RetryNotice : reason + "，未填入、未发送。");
            return;
        }
        WeChatArrowTrace.Mark(ArrowStage.DoubleClickSecondReady);
        // Hide any previous result BEFORE the asynchronous clipboard handoff.
        ClearActionNotice();
        if (attachment != null) await QaFillAttachment(attachment);
        else if (mixed) await QaFillMixed(row);
        else if (text != null) await QaFill(text, fromListGesture: true, doubleClicked:true, verifiedRow:row);
    }
    async void Entry_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // The arrow has its own single-use gesture. A second press must not also fill this row.
        if (IsQuickSendArrow(e.OriginalSource)) { e.Handled = true; return; }
        // Double-clicking the scrollbar or empty list space must not use the old selection.
        if (!ReferenceEquals(sender,ActiveEntryList) || dragInProgress ||
            !IsEntryFillZone(e.OriginalSource as DependencyObject) ||
            ItemAt(e.OriginalSource as DependencyObject) is not Entry entry || entry.Id != Selected?.Id) return;
        RememberCurrentSearch();
        if (listDraft != null && WeChatDraftQa.Supported(target) &&
            (GuardedRowText(entry) != null || TrialAttachment(entry) != null || SupportsMixedGesture(entry))) return;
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
        RevealSpeechEntry(saved);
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
    bool SupportsMixedGesture(Entry row) => portableWechatText && weChatQa!=null && target?.AppName=="微信" &&
        store.Data.Settings.DoubleClickAction=="fill" && (WechatMixedDraft.IsImageDraftCandidate(row) || PdfDraft.IsCandidate(row));

    async Task QaFillMixed(Entry row)
    {
        if (weChatQa==null || busy || modal || !SupportsMixedGesture(row)) return;
        if (PdfDraft.IsCandidate(row)) { await QaFillPdf(row,weChatQa); return; }
        busy=true;
        try
        {
            var selectedTarget=target;
            if (!ReferenceEquals(selectedTarget,target) || modal || row.DeletedAt!=null)
            {
                Status("会话或话术已变化，未填入、未发送。");
                return;
            }
            bool attempted=await weChatQa.TryFillMixed(()=>WechatMixedDraft.Prepare(row,store.AssetPath),()=>ReferenceEquals(selectedTarget,target) &&
                !modal && row.DeletedAt==null && !dragInProgress);
            Status(DraftClipboardPermit.Notice(WechatMixedDraft.Notice(row,attempted,weChatQa.ClipboardBlock),
                weChatQa.ClipboardBlock,weChatQa.LastClipboardPermit));
        }
        catch(Exception ex) when(ex is InvalidDataException or IOException or NotSupportedException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        { Status("图文未填入：" + (ex is InvalidDataException ? ex.Message : "有图片无法读取，请检查这个话术里的图片。") + " 未发送。"); }
        finally { busy=false; }
    }

    async Task QaFill(string text = WeChatQaSamples.ButtonText, bool fromListGesture = false, bool doubleClicked=false,
        Entry? verifiedRow=null)
    {
        if (listDraft == null || busy || modal) return;
        busy = true;
        try
        {
            var guard=listDraft;
            var destination=target;
            DraftTrace.Mark(DraftEvent.Filling);
            if (doubleClicked && fromListGesture && verifiedRow!=null && destination!=null &&
                quickSend.HasVerifiedCompose(destination))
            {
                var epoch=guard.GestureEpoch;
                bool filled=await quickSend.PrefillCurrent(destination,verifiedRow,text,()=>
                    ReferenceEquals(listDraft,guard) && epoch==guard.GestureEpoch &&
                    store.Data.Settings.DoubleClickAction=="fill");
                // Never try the optically guarded path again after the verified
                // provider may already have staged some or all of the content.
                Status(filled ? "已核对话术已填入，未发送。" : "未能核对填入结果，未发送。请检查当前草稿。");
                return;
            }
            if (doubleClicked) WeChatArrowTrace.Mark(ArrowStage.DoubleClickFillStarted);
            bool attempted = doubleClicked ? await guard.TryDoubleClick(text) : await guard.TryFill(text, fromListGesture);
            if (doubleClicked) WeChatArrowTrace.Mark(attempted ? ArrowStage.DoubleClickFillReturned :
                guard.ClipboardBlock==PreviewClipboard.Unsupported ? ArrowStage.DoubleClickClipboardUnsupported :
                ArrowStage.DoubleClickFillBlocked);
            DraftTrace.Mark(attempted ? DraftEvent.Attempted :
                WeChatQaClipboard.Unconfirmed(guard.ClipboardBlock)
                    ? DraftEvent.Unconfirmed : DraftEvent.Blocked);
            var permit=doubleClicked ? (guard as WeChatDraftQa)?.LastClipboardPermit : null;
            if (guard.ClipboardBlock != PreviewClipboard.RestoreIssue && permit?.Discarded!=true &&
                (!ReferenceEquals(listDraft,guard) || !ReferenceEquals(target,destination))) return;
            // A native dispatch count confirms delivery to Windows, not exact draft contents.
            string message=attempted ? "请核对消息输入框，未发送。" :
                WeChatQaClipboard.Unconfirmed(guard.ClipboardBlock)
                    ? guard.ClipboardBlock + "，未发送。" :
                (guard.ClipboardBlock ?? "未核对到测试窗口和光标") + "，未填入、未发送。";
            Status(DraftClipboardPermit.Notice(message,guard.ClipboardBlock,permit));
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
        var menu = ActiveEntryList.ContextMenu; menu.Items.Clear();
        if (ActiveEntryList.SelectedItem is SpeechGroupHeader group) { BuildSecondaryMenu(menu,group.Category); return; }
        if (Selected is not Entry entry)
        {
            AddMenu(menu,"新增话术",()=>Edit(null));
            AddMenu(menu,"新增二级分类",()=>{ var root=ChooseParentForNewCategory(); if(root!=null)NewCategoryUnder(root); },CurrentScopeCategories().Any(c=>c.ParentId==null));
            return;
        }
        if (entry.DeletedAt != null) { AddMenu(menu,"恢复这条资料",()=>{ store.RestoreEntry(entry.Id); Refresh(); }); return; }
        // The ordinary menu action may be copy-only without an accessible editor.
        // Don't advertise a second, false send/fill action for the same clipboard copy.
        bool copyOnly = DraftCompatibility.For(target?.AppName,composer != null) == DraftRoute.CopyOnly ||
            entry.Parts.Count == 1 && target != null && DraftCompatibility.ExternalAttachmentCopyOnly(target.AppName,entry.Parts[0].Kind);
        bool mixed = entry.Parts.Count > 1 && entry.Parts.Any(p=>p.Kind!="text");
        if (!copyOnly || mixed)
        {
            var fill = new MenuItem { Header = mixed ? "分段操作" : "填入聊天框（不发送）" };
            fill.Click += async (_,_) => { RememberCurrentSearch(); await FillFromList(); }; menu.Items.Add(fill);
        }
        if (target != null && DesktopLink.CanDirectSend(target))
        {
            var send = new MenuItem { Header = "直发到本地测试会话", IsEnabled = SendButton.IsEnabled };
            send.Click += async (_,_) => await UseSelected(true); menu.Items.Add(send);
        }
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
        AddMenu(menu,"如何批量操作？",()=>ThemedPrompt.Notify(this,"可在分类标签菜单复制或移动整个分组；单条话术支持拖动排序。","操作帮助"));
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
        var menu = BuildSpeechMenu();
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
        if (!ThemedPrompt.Confirm(this, "备份包含 " + data.Entries.Count + " 条资料、" + data.Categories.Count + " 个分类。\n恢复将替换当前资料库，替换前会自动备份现有资料。继续吗？", "恢复备份", "确认恢复")) return;
        store.Restore(zip); RefreshCategories(); Refresh(); Status("恢复完成。恢复前的资料保留在 backups 文件夹。"); RegisterKeys();
    }
    void DownloadSpeechTemplate()
    {
        var dialog = new SaveFileDialog { Filter = "Excel 可打开的 UTF-8 CSV (*.csv)|*.csv", FileName = "话术导入模板.csv" };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllText(dialog.FileName,CsvTransfer.Template,new System.Text.UTF8Encoding(true));
    }
    void ImportTextTable()
    {
        var dialog = new OpenFileDialog { Filter = "文字表格 (*.xlsx;*.csv)|*.xlsx;*.csv|Excel 工作簿 (*.xlsx)|*.xlsx|CSV 文字表格 (*.csv)|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        if (new FileInfo(dialog.FileName).Length > 25 * 1024 * 1024)
            throw new InvalidDataException("表格超过 25 MB，请拆成多个模板。");
        var preview = Path.GetExtension(dialog.FileName).ToLowerInvariant() switch
        {
            ".xlsx" => new CsvImportDialog(XlsxTextTransfer.ReadFirstVisibleSheet(dialog.FileName), store, groupScope, requireTemplate:true),
            ".csv" => new CsvImportDialog(File.ReadAllText(dialog.FileName), store, groupScope, requireTemplate:true),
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
        if (busy || modal || leavingAfterUpdate) return;
        modal = true;
        try
        {
            var dialog = new SettingsDialog(store,()=>Guard(ImportTextTable),()=>Guard(ExportCsv),()=>Guard(Backup),
                ()=>Guard(Restore),initialPage,()=>Guard(DownloadSpeechTemplate),personalWeChatDrafts:portableWechatText,
                checkForUpdates:ShowUpdateDialog) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                ThemeResources.ApplyMain(this, store.Data.Settings.Theme);
                SyncCategoryRail(); SyncContentTabs(); FontSize = store.Data.Settings.SidebarFontSize;
                ApplyDockSettings(); UpdateDensity(); UpdateSearchVisibility(); Preview(); Status("设置已保存。"); RegisterKeys();
            }
        }
        finally { modal = false; }
        if (leavingAfterUpdate) Close();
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
        if (msg==0x0006) // WM_ACTIVATE: LOWORD(wParam) is activation state, lParam is the other top-level HWND
        {
            int state=(int)(wParam.ToInt64()&0xffff);
            weChatQa?.ObserveArrowPanelActivation(state!=0,lParam);
            if(IsOrdinaryArrow) WeChatArrowTrace.Mark(state==0 ? ArrowStage.ArrowPanelDeactivated : ArrowStage.ArrowPanelActivated);
        }
        if (IsOrdinaryArrow && msg is 0x0201 or 0x0202 or 0x0203)
            WeChatArrowTrace.Mark(msg==0x0202 ? ArrowStage.ArrowPanelNativeUp : ArrowStage.ArrowPanelNativeDown);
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
        // Keep the chat foreground on the very first toggle, before there is a binding.
        if (msg == 0x0021 && ((lParam.ToInt64() >> 16) & 0xffff) is 0x0201 or 0x0203)
        {
            if (portableWechatText && (target==null || target.AppName=="微信"))
            {
                // Reconcile an eligible native main-frame replacement on
                // the very first row/arrow press, before the docking timer
                // and before WPF can activate this sidebar.
                RefreshWeChatDockLifetime();
                FollowForeground(DesktopLink.GetForegroundWindow(),weChatOnly:true);
            }
            if (PreserveQuickSendFocus() || (AttachToggleButton.IsVisible &&
                DesktopLink.TryCursorPoint(out var cursor) &&
                AttachToggleButton.InputHitTest(AttachToggleButton.PointFromScreen(cursor))!=null))
            { handled = true; return (IntPtr)3; } // MA_NOACTIVATE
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
        if (msg == 0x0021 && listDraft is {} draftGuard &&
            (portableWechatText || QaTextButton.IsVisible || ConfirmTrialChat.IsVisible) && WeChatDraftQa.GetCursorPos(out var listCursor))
        {
            DraftTrace.Mark(DraftEvent.ForegroundPairMouseActivate);
            bool protectedBinding=draftGuard.ProtectMouseActivation();
            if (!protectedBinding && !draftGuard.PreserveForegroundForDraftPair())
            { DraftTrace.Mark(DraftEvent.ForegroundPairMouseActivateRefused); return IntPtr.Zero; }
            var local = QaTextButton.IsVisible ? QaTextButton.PointFromScreen(new System.Windows.Point(listCursor.X,listCursor.Y)) : default;
            bool qaButton = QaTextButton.IsVisible && local.X >= 0 && local.Y >= 0 && local.X < QaTextButton.ActualWidth && local.Y < QaTextButton.ActualHeight;
            var screen = new System.Windows.Point(listCursor.X,listCursor.Y);
            var gestureList = ActiveEntryList;
            var listPoint = gestureList.PointFromScreen(screen);
            var hit = listPoint.X >= 0 && listPoint.Y >= 0 && listPoint.X < gestureList.ActualWidth && listPoint.Y < gestureList.ActualHeight
                ? gestureList.InputHitTest(listPoint) as DependencyObject : null;
            var item = RoutedRow(gestureList,hit);
            if (item?.Content is Entry row && IsEntryFillZone(hit) &&
                (GuardedRowText(row)!=null || TrialAttachment(row)!=null || SupportsMixedGesture(row)) ||
                protectedBinding && (qaButton || item?.Content is SpeechGroupHeader || ProtectCategoryHit(screen)))
            { DraftTrace.Mark(DraftEvent.ForegroundPairMouseActivationRow); handled = true; return (IntPtr)3; }
            DraftTrace.Mark(DraftEvent.UnprotectedHit);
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
