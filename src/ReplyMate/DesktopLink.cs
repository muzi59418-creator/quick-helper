using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;

namespace ReplyMate;
public record TargetWindow(IntPtr Handle, int ProcessId, string ProcessName, string Title, string AppName)
{
    public override string ToString() => AppName + " · " + Title;
}
public static class DesktopLink
{
    public static string LastComposerDiagnostic { get; private set; } = "请先点击聊天输入框。";
    // A process name, title image or caret alone cannot prove the recipient or pending payload.
    internal static TestChatWindow? LocalChat(TargetWindow target) =>
        target.AppName == "本地测试窗口" && FindLocalTestWindow(target.Handle, target.ProcessId) is { } chat &&
        target.Title == chat.Title ? chat : null;
    public static bool CanDirectSend(TargetWindow target) => LocalChat(target) != null;

    static TestChatWindow? FindLocalTestWindow(IntPtr handle, int processId) =>
        handle != IntPtr.Zero && processId == Environment.ProcessId
            ? HwndSource.FromHwnd(handle)?.RootVisual as TestChatWindow
            : null;
    public static void EnsureDirectSendAllowed(TargetWindow target)
    {
        if (!CanDirectSend(target)) throw new InvalidOperationException("“" + target.AppName + "”尚未通过直接发送验收。请使用“填入”，检查内容后手动发送。");
    }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    internal static bool KeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    internal static bool TryCursorPoint(out System.Windows.Point position)
    {
        bool found = GetCursorPos(out var point);
        position = new System.Windows.Point(point.X,point.Y);
        return found;
    }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, uint attribute, out Rect r, int size);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder text, int count);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint id);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint type; public InputUnion union; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public KeyInput key; [FieldOffset(0)] public MouseInput mouse; }
    [StructLayout(LayoutKind.Sequential)] struct KeyInput { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int x, y; public uint data, flags, time; public UIntPtr extra; }
    // SendInput may return before Windows updates LASTINPUTINFO. Give a
    // complete prefill batch one known event time; only the dispatching
    // thread may identify this batch, not a previous gesture's batch.
    [ThreadStatic] static (long Id,uint Tick) lastPrefill;
    internal static (long Id,uint Tick) LastPrefill=>lastPrefill;
    static uint DispatchPrefill(Input[] inputs)
    {
        uint tick=unchecked((uint)Environment.TickCount64);
        for (int i=0;i<inputs.Length;i++) inputs[i].union.key.time=tick;
        uint count=SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>());
        if (count==inputs.Length) lastPrefill=(lastPrefill.Id+1,tick);
        return count;
    }
    internal static void PasteQaText() => Keys(0x11, 0x56);

    internal static WeChatArrowOutcome RequestWeChatSend(TargetWindow target,WeChatSendShortcut shortcut,Func<bool> safe)
    {
        WeChatArrowTrace.Mark(ArrowStage.NativeSubmitEntered);
        if (target.AppName!="微信" || !target.ProcessName.Equals("Weixin",StringComparison.OrdinalIgnoreCase) ||
            !safe() || KeyDown(1) || KeyDown(2) || KeyDown(4) ||
            KeyDown(0x10) || KeyDown(0x11) || KeyDown(0x12) || KeyDown(0x5b) || KeyDown(0x5c) ||
            KeyDown(0x0d) || KeyDown(0x1b) || GetForegroundWindow()!=target.Handle ||
            GetWindowThreadProcessId(target.Handle,out uint pid)==0 || pid!=(uint)target.ProcessId ||
            GetForegroundWindow()!=target.Handle)
        {
            WeChatArrowTrace.Mark(ArrowStage.NativeSubmitBlocked);
            return WeChatArrowOutcome.DraftOnly;
        }
        try
        {
            switch (shortcut)
            {
                case WeChatSendShortcut.Enter: Keys(0x0d); break;
                case WeChatSendShortcut.CtrlEnter: Keys(0x11,0x0d); break;
                default: return WeChatArrowOutcome.DraftOnly;
            }
            WeChatArrowTrace.Mark(ArrowStage.NativeSubmitRequested);
            return WeChatArrowOutcome.Requested;
        }
        catch
        {
            WeChatArrowTrace.Mark(ArrowStage.NativeSubmitUncertain);
            return WeChatArrowOutcome.Uncertain;
        }
    }
    // Deliver one batch of printable Unicode packets. There are no virtual
    // command keys, line breaks, Tab, Enter or clipboard writes on this path.
    internal static uint TypePreviewLine(string text)
    {
        if (!WeChatQaClipboard.CanTypePreviewLine(text)) return 0;
        var inputs = new Input[2 * text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            var key = new KeyInput { scan = text[i], flags = 0x0004 }; // KEYEVENTF_UNICODE
            inputs[2*i] = new Input { type = 1, union = new InputUnion { key = key } };
            key.flags |= 0x0002; // KEYEVENTF_KEYUP
            inputs[2*i+1] = new Input { type = 1, union = new InputUnion { key = key } };
        }
        return DispatchPrefill(inputs);
    }
    public static string Label(string name) => name.ToLowerInvariant() switch { "weixin" or "wechat" => "微信", "wxwork" => "企业微信", "dingtalk" => "钉钉", _ => "其他窗口" };
    public static bool Supported(string name) => Label(name) switch
    {
        "微信" => true,
        "企业微信" or "钉钉" => !AppEdition.WeChatOnly,
        _ => false
    };
    internal static bool EditionAllows(TargetWindow t) => !AppEdition.WeChatOnly ||
        (t.AppName == "微信" && Label(t.ProcessName) == "微信");
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint command);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd,StringBuilder name,int capacity);

    // A Qt image viewer can be an unowned, resizable top-level window in the same
    // Weixin process. Positively identify the main frame, not a translated list of
    // forbidden viewer captions. A conversation name never counts as an app name.
    internal static bool WeChatMainFrame(string windowClass,string title,uint style,uint extended,bool owned)
    {
        const uint child=0x40000000, resizeAndMinMax=0x00070000, toolOrNoActivate=0x08000080;
        if (owned || (style & (child|resizeAndMinMax))!=resizeAndMinMax ||
            (extended & toolOrNoActivate)!=0) return false;
        const string suffix="QWindowIcon";
        if (windowClass!="WeChatMainWndForPC")
        {
            if (!windowClass.StartsWith("Qt",StringComparison.Ordinal) ||
                !windowClass.EndsWith(suffix,StringComparison.Ordinal) ||
                windowClass.Length<=2+suffix.Length) return false;
            foreach (char digit in windowClass.AsSpan(2,windowClass.Length-2-suffix.Length))
                if (!char.IsAsciiDigit(digit)) return false;
        }
        // Keep an optional unread counter; reject filenames, media captions and
        // any other descriptive suffix, even if the first word is WeChat.
        if (title.Length is 0 or >31) return false;
        var label=title.AsSpan().Trim();
        int start=label.IndexOfAny('(','（');
        if (start>0)
        {
            if (label[^1]!=(label[start]=='('?')':'）')) return false;
            var count=label[(start+1)..^1];
            if (!count.IsEmpty && count[^1]=='+') count=count[..^1];
            if (count.Length is 0 or >6) return false;
            foreach (char digit in count) if (!char.IsAsciiDigit(digit)) return false;
            label=label[..start].TrimEnd();
        }
        return label.SequenceEqual("微信") || label.Equals("WeChat",StringComparison.OrdinalIgnoreCase)
            || label.Equals("Weixin",StringComparison.OrdinalIgnoreCase);
    }

    static string? WeChatFrameCaption(IntPtr h)
    {
        var cls=new StringBuilder(96);
        if (GetClassName(h,cls,cls.Capacity)==0) return null;
        uint style=(uint)GetDockWindowStyle(h,-16), extended=(uint)GetDockWindowStyle(h,-20);
        if (extended==0 && Marshal.GetLastWin32Error()!=0) return null;
        var buffer=new StringBuilder(33);
        if (GetWindowText(h,buffer,buffer.Capacity) is 0 or >31) return null;
        var caption=buffer.ToString();
        return WeChatMainFrame(cls.ToString(),caption,style,extended,GetWindow(h,4)!=IntPtr.Zero) ? caption : null;
    }

    // On a new binding only, fail closed if two windows are indistinguishable.
    // Never use z-order / MainWindowHandle as a tie-breaker. Only same-process
    // WeChat windows are inspected. Never enumerate when revalidating an existing target.
    static string? DockCaption(IntPtr h,uint pid,string name)
    {
        if (Label(name)!="微信")
        {
            var text=new StringBuilder(512);
            return GetWindowText(h,text,text.Capacity)>0 ? text.ToString() : null;
        }
        var caption=WeChatFrameCaption(h);
        if (caption==null) return null;
        bool unique=EnumWindows((other,_) => {
            if (other==h || GetWindow(other,4)!=IntPtr.Zero || !EligibleWeChatMainFrame(IsWindowVisible(other),IsIconic(other))) return true;
            GetWindowThreadProcessId(other,out var otherPid);
            return otherPid!=pid || WeChatFrameCaption(other)==null;
        },IntPtr.Zero);
        return unique ? caption : null;
    }

    internal static bool OtherWeChatWindow(TargetWindow? bound,IntPtr foreground)
    {
        if (bound?.AppName!="微信" || foreground==IntPtr.Zero || foreground==bound.Handle) return false;
        GetWindowThreadProcessId(foreground,out var pid);
        return KeepWeChatMain(bound,foreground,pid,AvailableWeChatFrame(bound));
    }
    internal static bool EligibleWeChatMainFrame(bool visible,bool iconic) => visible && !iconic;
    internal static bool AvailableWeChatFrame(TargetWindow target) => VisibleBoundFrame(target) && Alive(target);
    // Lifecycle polling is not admission. Use only native ownership and
    // visibility here; qualifying a visible composer still validates its
    // class/title, so a caption repaint isn't mistaken for hide/reopen.
    internal static bool VisibleBoundFrame(TargetWindow target) =>
        EligibleWeChatMainFrame(IsWindowVisible(target.Handle),IsIconic(target.Handle)) &&
        GetWindowThreadProcessId(target.Handle,out var pid)!=0 && pid==target.ProcessId;
    internal static bool KeepWeChatMain(TargetWindow? bound,IntPtr candidate,uint pid,bool available) =>
        available && bound?.AppName=="微信" && candidate!=IntPtr.Zero && candidate!=bound.Handle && pid==bound.ProcessId;

    internal static TargetWindow? ForegroundChat(IntPtr hwnd)
    {
        // Inspect the foreground owner only. Never enumerate unrelated window titles on every tick.
        if (hwnd==IntPtr.Zero || GetForegroundWindow()!=hwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd) ||
            GetWindow(hwnd,4) != IntPtr.Zero || !GetWindowRect(hwnd,out var r) || r.Width<250 || r.Height<180)
            return null;
        GetWindowThreadProcessId(hwnd,out var pid);
        if (pid==0 || (int)pid==Environment.ProcessId) return null;
        try
        {
            using var process=Process.GetProcessById((int)pid);
            var name=process.ProcessName;
            if (!Supported(name)) return null;
            var caption=DockCaption(hwnd,pid,name);
            if (caption==null || GetForegroundWindow()!=hwnd) return null;
            return new TargetWindow(hwnd,(int)pid,name,caption,Label(name));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return null; }
    }

    public static List<TargetWindow> Windows(bool all = false)
    {
        var windows = new List<TargetWindow>();
        EnumWindows((h, _) => {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            try
            {
                using var p = Process.GetProcessById((int)pid); var name = p.ProcessName;
                bool fixture = FindLocalTestWindow(h, (int)pid) != null;
                if ((int)pid == Environment.ProcessId && !fixture) return true;
                if (!Supported(name) && (AppEdition.WeChatOnly || (!all && !fixture))) return true;
                GetWindowRect(h, out var r);
                if (!IsIconic(h) && (r.Width < 250 || r.Height < 180)) return true;
                var caption=DockCaption(h,pid,name);
                if (caption!=null) windows.Add(new TargetWindow(h, (int)pid, name, caption, fixture ? "本地测试窗口" : Label(name)));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return windows;
    }
    public static bool Alive(TargetWindow t)
    {
        if (!EditionAllows(t) || !IsWindow(t.Handle)) return false;
        GetWindowThreadProcessId(t.Handle, out var pid);
        // A cached handle/PID alone must not qualify a new viewer for input.
        return pid == t.ProcessId && (t.AppName!="微信" && Label(t.ProcessName)!="微信" || WeChatFrameCaption(t.Handle)!=null);
    }
    public static void FitFloatingWindow(Window panel, System.Drawing.Point? savedPosition, double desiredHeight, double minimumHeight)
    {
        var handle = new WindowInteropHelper(panel).Handle;
        if (!GetWindowRect(handle, out var bounds)) return;
        // For older libraries, WPF has already applied the saved logical position.
        var anchor = savedPosition ?? new System.Drawing.Point(bounds.Left, bounds.Top);
        var screen = System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea;
        var workArea = new PixelBox(screen.Left, screen.Top, screen.Width, screen.Height);
        const uint noFocusOrZOrder = 0x0004 | 0x0010; // SWP_NOZORDER | SWP_NOACTIVATE
        for (int pass = 0; pass < 2; pass++)
        {
            var scale = WindowScale(panel, GetDpiForWindow(handle));
            panel.MinHeight = DockGeometry.FitMinimumHeight(minimumHeight, scale, workArea.Height);
            var height = DockGeometry.FitOuterHeight(desiredHeight, scale, workArea.Height);
            var position = DockGeometry.ClampWindowPosition(anchor, workArea, bounds.Width, height);
            if (position.X == bounds.Left && position.Y == bounds.Top && height == bounds.Height) return;
            if (!SetWindowPos(handle, IntPtr.Zero, position.X, position.Y, bounds.Width, height, noFocusOrZOrder)) return;
            // Moving to another screen can resize the window in pixels. Clamp again with its new size.
            if (pass == 0 && !GetWindowRect(handle, out bounds)) return;
        }
    }
    static double WindowScale(Window window, uint dpi) =>
        dpi > 0 ? dpi / 96d : System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleY;

    [DllImport("user32.dll", EntryPoint="GetWindowLongW", SetLastError=true)]
    static extern int GetDockWindowStyle(IntPtr hwnd,int index);
    static bool NonTopmost(IntPtr hwnd)
    {
        int styles=GetDockWindowStyle(hwnd,-20); // GWL_EXSTYLE
        return (styles!=0 || Marshal.GetLastWin32Error()==0) && (styles & 8)==0; // WS_EX_TOPMOST
    }

    internal static uint? DockFlags(bool changed,bool foreground,bool panelVisible,bool pinned,bool above)
    {
        bool lift=foreground && panelVisible && !pinned && !above;
        if (!changed && !lift) return null;
        const uint noActivation=0x0010 | 0x0200; // NOACTIVATE | NOOWNERZORDER
        return noActivation | (lift ? 0u : 0x0004u) | (changed ? 0u : 0x0003u);
    }

    public static void Dock(Window panel, TargetWindow target, string side, bool collapsed, double preferredWidth)
    {
        if (!Alive(target) || !IsWindowVisible(target.Handle) || IsIconic(target.Handle) || !GetWindowRect(target.Handle, out var r)) return;
        var screen = System.Windows.Forms.Screen.FromHandle(target.Handle).WorkingArea;
        var handle = new WindowInteropHelper(panel).Handle;
        var targetVisible = r;
        if (DwmGetWindowAttribute(target.Handle,9,out var tv,Marshal.SizeOf<Rect>()) == 0) targetVisible = tv;
        // Moving our per-monitor-aware window may change its DPI. Re-read its own scale/frame
        // once after that move instead of trusting the chat application's DPI awareness.
        for (int pass = 0; pass < 2; pass++)
        {
            if (!GetWindowRect(handle, out var own)) return;
            var ownVisible = own;
            if (DwmGetWindowAttribute(handle,9,out var ov,Marshal.SizeOf<Rect>()) == 0) ownVisible = ov;
            var dpi = GetDpiForWindow(handle);
            double scale = WindowScale(panel, dpi);
            int leftInset = ownVisible.Left-own.Left, topInset = ownVisible.Top-own.Top;
            int horizontalInset = own.Width-ownVisible.Width, verticalInset = own.Height-ownVisible.Height;
            double desiredMinimum = collapsed ? WindowHeightPreference.CollapsedHeight : WindowHeightPreference.ExpandedMinimum;
            panel.MinHeight = DockGeometry.FitMinimumHeight(desiredMinimum, scale, screen.Height + verticalInset);
            int minimumVisibleHeight = Math.Max(1,(int)Math.Ceiling(panel.MinHeight*scale)-verticalInset);
            int visibleHeight = collapsed ? minimumVisibleHeight : Math.Max(minimumVisibleHeight,targetVisible.Height);
            var placement = DockGeometry.Place(new PixelBox(targetVisible.Left,targetVisible.Top,targetVisible.Width,targetVisible.Height),new PixelBox(screen.Left,screen.Top,screen.Width,screen.Height),DockGeometry.VisibleWidth(preferredWidth,scale,horizontalInset),visibleHeight,side);
            int x = placement.Left-leftInset, y = placement.Top-topInset, w = placement.Width+horizontalInset, h = placement.Height+verticalInset;
            // Follow the foreground chat without becoming globally topmost or stealing typing focus.
            bool changed=own.Left!=x || own.Top!=y || own.Width!=w || own.Height!=h;
            // HWND_TOP can be refused for a background process. When the two
            // frames are side by side, follow immediately BEHIND the foreground
            // chat instead. This is still above the browser and keeps chat focus.
            bool beside=placement.Left>=targetVisible.Right || placement.Right<=targetVisible.Left;
            bool adjacent=GetWindow(target.Handle,3)==handle || // GW_HWNDPREV
                (beside && GetWindow(target.Handle,2)==handle); // GW_HWNDNEXT
            if (DockFlags(changed,GetForegroundWindow()==target.Handle,panel.IsVisible,panel.Topmost,adjacent) is uint flags)
            {
                // Never anchor behind a topmost window: that can promote the panel.
                // Overlapping/maximized chat retains the non-activating HWND_TOP path.
                bool lift=(flags & 4)==0;
                var after=lift && beside && NonTopmost(target.Handle) ? target.Handle : IntPtr.Zero;
                if (lift && GetForegroundWindow()!=target.Handle) return;
                if (!SetWindowPos(handle,after,x,y,w,h,flags)) return;
                // Close the race if the chat was pinned during SetWindowPos.
                if (after!=IntPtr.Zero && !panel.Topmost && (GetDockWindowStyle(handle,-20) & 8)!=0)
                    SetWindowPos(handle,new IntPtr(-2),0,0,0,0,0x213); // HWND_NOTOPMOST, no activate/move/size
            }
            if (GetDpiForWindow(handle) == dpi) break;
        }
    }
    public static AutomationElement? FocusedComposer(TargetWindow target, bool allowPointerHint = true)
    {
        try
        {
            if (GetForegroundWindow() != target.Handle || !Alive(target)) { LastComposerDiagnostic = "目标窗口未处于前台。"; return null; }
            var e = AutomationElement.FocusedElement;
            if (e == null) { LastComposerDiagnostic = "系统没有报告当前键盘焦点控件。"; return null; }
            var focusedType = e.Current.ControlType;
            if (focusedType != ControlType.Edit && focusedType != ControlType.Document)
            {
                // Some WPF windows report their top-level Window as the global focused
                // element. Recheck inside the selected target and accept only one editable
                // descendant that explicitly reports keyboard focus. If that provider omits
                // focus state, the pointer may suggest a candidate for the sidebar only.
                // Delivery always requires reported keyboard focus.
                var descendants = AutomationElement.FromHandle(target.Handle).FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
                var focusedEditors = descendants.Cast<AutomationElement>().Where(candidate =>
                {
                    var current = candidate.Current;
                    return current.HasKeyboardFocus && (current.ControlType == ControlType.Edit || current.ControlType == ControlType.Document);
                }).ToArray();
                if (focusedEditors.Length == 1) e = focusedEditors[0];
                else if (focusedEditors.Length == 0 && allowPointerHint && GetCursorPos(out var cursor) && GetWindowRect(target.Handle, out var targetRect))
                {
                    var cursorPoint = new System.Windows.Point(cursor.X, cursor.Y);
                    var pointedEditors = descendants.Cast<AutomationElement>().Where(candidate =>
                    {
                        var current = candidate.Current;
                        var bounds = current.BoundingRectangle;
                        var label = current.Name + " " + current.AutomationId;
                        return current.ProcessId == target.ProcessId && current.IsEnabled && !current.IsPassword &&
                            (current.ControlType == ControlType.Edit || current.ControlType == ControlType.Document) &&
                            !label.Contains("搜索") && !label.Contains("查找") && !label.Contains("search", StringComparison.OrdinalIgnoreCase) && !label.Contains("密码") &&
                            !bounds.IsEmpty && bounds.Contains(cursorPoint) && bounds.Top >= targetRect.Top + targetRect.Height * .35 &&
                            bounds.Left >= targetRect.Left && bounds.Right <= targetRect.Right + 3 && bounds.Bottom <= targetRect.Bottom + 3;
                    }).ToArray();
                    if (pointedEditors.Length == 1) e = pointedEditors[0];
                }
            }
            if (target.AppName == "钉钉" && (e.Current.ControlType != ControlType.Edit ||
                !e.Current.AutomationId.EndsWith("widget_input_wnd.textEditWidget.textEdit", StringComparison.Ordinal)))
            { LastComposerDiagnostic = "当前不是钉钉消息输入框。"; return null; }
            if (e.Current.ProcessId != target.ProcessId) { LastComposerDiagnostic = "当前焦点属于其他窗口。"; return null; }
            // A control returned by AutomationElement.FocusedElement already has keyboard focus.
            // Some Qt chat editors report IsKeyboardFocusable=false even while focused and writable.
            if (!e.Current.IsEnabled || e.Current.IsPassword) { LastComposerDiagnostic = "当前焦点控件不可编辑（启用: " + e.Current.IsEnabled + "，密码框: " + e.Current.IsPassword + "）。"; return null; }
            var type = e.Current.ControlType;
            if (type != ControlType.Edit && type != ControlType.Document) { LastComposerDiagnostic = "当前焦点不是文字输入框（" + type.ProgrammaticName.Replace("ControlType.","") + "）。"; return null; }
            var label = e.Current.Name + " " + e.Current.AutomationId;
            if (label.Contains("搜索") || label.Contains("查找") || label.Contains("search", StringComparison.OrdinalIgnoreCase) || label.Contains("密码")) { LastComposerDiagnostic = "当前焦点是搜索框或密码框。"; return null; }
            GetWindowRect(target.Handle, out var r); var bounds = e.Current.BoundingRectangle;
            // Compose areas are below the history; exclude top search boxes and off-window elements.
            if (bounds.IsEmpty || bounds.Top < r.Top + r.Height * .35 || bounds.Left < r.Left || bounds.Right > r.Right + 3 || bounds.Bottom > r.Bottom + 3) { LastComposerDiagnostic = "当前焦点位置不在聊天输入区域。"; return null; }
            if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && ((ValuePattern)value).Current.IsReadOnly) { LastComposerDiagnostic = "当前聊天输入框为只读。"; return null; }
            LastComposerDiagnostic = "已识别聊天输入框。";
            return e;
        }
        catch (Exception ex) { LastComposerDiagnostic = "读取聊天输入框失败（" + ex.GetType().Name + "）。"; return null; }
    }
    internal static string? DingTalkConversation(TargetWindow target)
    {
        if (target.AppName != "钉钉" || !Alive(target)) return null;
        try
        {
            var root = AutomationElement.FromHandle(target.Handle);
            var conditions = new AndCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty,"title_label"),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text),
                new PropertyCondition(AutomationElement.IsOffscreenProperty,false));
            var names = root.FindAll(TreeScope.Descendants,conditions).Cast<AutomationElement>()
                .Select(e => e.Current.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Take(2).ToArray();
            return names.Length == 1 ? names[0] : null;
        }
        catch { return null; }
    }
    public static string? ReadDraft(AutomationElement e)
    {
        try
        {
            if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var p)) return ((ValuePattern)p).Current.Value;
            if (e.TryGetCurrentPattern(TextPattern.Pattern, out var t)) return ((TextPattern)t).DocumentRange.GetText(-1).TrimEnd('\r', '\n');
        }
        catch { }
        return null;
    }
    public static async Task<bool> Paste(TargetWindow target, AutomationElement input, IntPtr panel,
        Func<bool> stillBound, Func<Task<uint>> prepareClipboard, bool send, string? expectedText,
        string? confirmedConversation = null)
    {
        if (send) EnsureDirectSendAllowed(target);
        if (expectedText!=null && LocalChat(target) is {} owned)
        {
            // The local app owns the composer. Use the same staging operation
            // as its arrow; the genuine external draft paths remain separate.
            if (send) return await owned.SendLocalText(target,expectedText,stillBound,()=>owned.ComposerFocused);
            return await owned.PrefillLocalText(target,expectedText,stillBound,()=>owned.ComposerFocused);
        }
        uint clipboardSequence = 0;
        return await DeliveryWorkflow.Execute(new DeliveryPort {
            Available = () => stillBound() && Alive(target) && IsWindowVisible(target.Handle) && !IsIconic(target.Handle),
            CanActivateTarget = () => {
                var foreground = GetForegroundWindow();
                return foreground == target.Handle || (panel != IntPtr.Zero && foreground == panel);
            },
            PrepareClipboard = async () => { clipboardSequence = await prepareClipboard(); },
            VerifyClipboard = () => {
                if (expectedText != null)
                    DeliveryChecks.EnsureClipboardText(expectedText, Clipboard.ContainsText(TextDataFormat.UnicodeText) ? Clipboard.GetText(TextDataFormat.UnicodeText) : null);
                DeliveryChecks.EnsureClipboardUnchanged(clipboardSequence, ClipboardAccess.GetClipboardSequenceNumber());
            },
            Foreground = () => GetForegroundWindow() == target.Handle,
            ActivateTarget = () => {
                if (GetForegroundWindow() != target.Handle && !SetForegroundWindow(target.Handle) && GetForegroundWindow() != target.Handle)
                    throw new InvalidOperationException("无法切换到目标窗口，请先点一下目标窗口。");
                return Task.CompletedTask;
            },
            InputFocused = async () => {
                try
                {
                    return await Task.Run(() => {
                        var actual = FocusedComposer(target, allowPointerHint: false);
                        return actual != null && Automation.Compare(actual, input) &&
                            (target.AppName != "钉钉" ||
                             confirmedConversation != null && DingTalkConversation(target) == confirmedConversation);
                    }).WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (TimeoutException) { return false; }
                catch (ElementNotAvailableException) { return false; }
            },
            ReadDraft = () => Task.Run(() => ReadDraft(input)).WaitAsync(TimeSpan.FromSeconds(2)),
            HasPendingAttachments = () => FindLocalTestWindow(target.Handle, target.ProcessId)?.HasPendingAttachments == true,
            PasteAtEnd = () => {
                if (GetForegroundWindow() != target.Handle || !Alive(target)) throw new InvalidOperationException("目标窗口发生变化，已停止输入。");
                // Direct-send is allowed only from an empty draft, so it needs no caret move.
                // Fill mode still appends to the end of any existing draft.
                if (!send) Keys(0x11,0x23);
                if (GetForegroundWindow() != target.Handle || !Alive(target)) throw new InvalidOperationException("目标窗口发生变化，已停止输入。");
                DeliveryChecks.EnsureClipboardUnchanged(clipboardSequence, ClipboardAccess.GetClipboardSequenceNumber());
                Keys(0x11,0x56);
            },
            Send = () => {
                EnsureDirectSendAllowed(target);
                if (GetForegroundWindow() != target.Handle) throw new InvalidOperationException("目标窗口发生变化，未自动发送。请检查聊天框。");
                // Never dispatch a global Enter. Even the legacy menu targets the exact native
                // fixture and rechecks its own editor after the last asynchronous focus probe.
                var chat = LocalChat(target) ?? throw new InvalidOperationException("测试会话已变化，未发送。");
                if (!stillBound() || !chat.ComposerFocused) throw new InvalidOperationException("测试输入框焦点已变化，未发送。");
                chat.SendExactDraft(expectedText);
            }
        },expectedText,send);
    }
    public static string NormalizeDraft(string text) => DeliveryWorkflow.NormalizeDraft(text);
    static void Keys(params ushort[] keys)
    {
        var inputs = keys.Select(k => new Input { type = 1, union = new InputUnion { key = new KeyInput { vk = k } } }).Concat(keys.Reverse().Select(k => new Input { type = 1, union = new InputUnion { key = new KeyInput { vk = k, flags = 2 } } })).ToArray();
        var count=keys is [0x11,0x56] ? DispatchPrefill(inputs) :
            SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>());
        if (count != inputs.Length) throw new InvalidOperationException("系统未接受输入，请检查目标软件是否以管理员权限运行。");
    }
    public static bool ParseHotkey(string text, out uint modifiers, out uint key)
    {
        modifiers = 0x4000; key = 0;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in parts)
        {
            if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) modifiers |= 2;
            else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= 1;
            else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= 4;
            else if (p.Length == 1 && char.IsAsciiLetterOrDigit(p[0]) && key == 0) key = char.ToUpperInvariant(p[0]);
            else return false;
        }
        return (modifiers & 7) != 0 && key != 0;
    }
}
