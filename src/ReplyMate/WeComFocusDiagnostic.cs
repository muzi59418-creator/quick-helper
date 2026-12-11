using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Automation;
using Accessibility;

namespace ReplyMate;

// Private, opt-in integration diagnostics. No activation, input, clipboard access,
// library loading, UI text/name/value reads, or persisted window titles.
internal static class WeComFocusDiagnostic
{
    const int Schema = 4;
    const int ProbeMilliseconds = 2000;
    const int ForegroundSettleMilliseconds = 750;
    const int MaximumRawNodes = 128;
    const int MaximumFocusDepth = 8;
    const uint ClientObject = unchecked((uint)-4);
    const uint GuiMenuOrResize = 0x0000001Eu;
    const int AccessibleTextRole = 0x2A;
    const int AccessibleReadOnly = 0x40;
    static readonly Guid AccessibleId = new("618736E0-3C3D-11CF-810C-00AA00389B71");

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public NativeRect CaretRect;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] static extern bool LogicalToPhysicalPointForPerMonitorDPI(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPhysicalPoint(NativePoint point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder value, int capacity);
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(IntPtr window, uint objectId, ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromPoint(NativePoint point, [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible,
        [MarshalAs(UnmanagedType.Struct)] out object? child);
    [DllImport("oleacc.dll")]
    static extern int WindowFromAccessibleObject([MarshalAs(UnmanagedType.Interface)] IAccessible accessible, out IntPtr window);

    public static int Run(string[] args)
    {
        // This mode must have an explicit, new report file. It never falls back to
        // the user's ReplyMate data directory, nor overwrites an earlier report.
        var reportIndex = Array.IndexOf(args, "--report");
        if (reportIndex < 0 || reportIndex + 1 >= args.Length) return 2;
        var waitIndex = Array.IndexOf(args, "--wait-seconds");
        var waitSeconds = 15;
        if (waitIndex >= 0 && (waitIndex + 1 >= args.Length ||
            !int.TryParse(args[waitIndex + 1], out waitSeconds) || waitSeconds < 1 || waitSeconds > 30)) return 2;
        var captureDelayIndex = Array.IndexOf(args, "--capture-after-foreground-ms");
        var captureAfterForegroundMs = ForegroundSettleMilliseconds;
        if (captureDelayIndex >= 0 && (captureDelayIndex + 1 >= args.Length ||
            !int.TryParse(args[captureDelayIndex + 1], out captureAfterForegroundMs) ||
            captureAfterForegroundMs < ForegroundSettleMilliseconds || captureAfterForegroundMs > 15000)) return 2;
        if (captureAfterForegroundMs >= waitSeconds * 1000) return 2;
        try
        {
            var path = Path.GetFullPath(args[reportIndex + 1]);
            // Reserve the explicit destination before waiting, so an existing file
            // cannot accidentally be replaced and path errors do not trigger probing.
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var report = Capture(waitSeconds, captureAfterForegroundMs);
            JsonSerializer.Serialize(output, report, new JsonSerializerOptions { WriteIndented = true });
            return 0;
        }
        catch { return 1; }
    }

    static object Capture(int waitSeconds, int captureAfterForegroundMs)
    {
        var clock = Stopwatch.StartNew();
        IntPtr target = IntPtr.Zero;
        uint processId = 0;
        while (clock.Elapsed.TotalSeconds < waitSeconds)
        {
            var candidate = GetForegroundWindow();
            GetWindowThreadProcessId(candidate, out var candidateProcess);
            try
            {
                using var process = Process.GetProcessById((int)candidateProcess);
                if (process.ProcessName.Equals("WXWork", StringComparison.OrdinalIgnoreCase))
                {
                    target = candidate;
                    processId = candidateProcess;
                    break;
                }
            }
            catch { }
            Thread.Sleep(100);
        }
        if (target == IntPtr.Zero) return new { schema = Schema, status = "no_foreground_wecom", waitSeconds };
        // Avoid sampling the activation transition. This proves only a stable
        // foreground window, not that the user clicked a particular editor. An
        // explicit longer delay leaves time for an independently observed click.
        var settledAt = clock.ElapsedMilliseconds + captureAfterForegroundMs;
        while (clock.ElapsedMilliseconds < settledAt)
        {
            if (!StillForeground(target, processId)) return new { schema = Schema, status = "focus_changed" };
            if (clock.Elapsed.TotalSeconds >= waitSeconds)
                return new { schema = Schema, status = "foreground_not_settled", waitSeconds, captureAfterForegroundMs };
            Thread.Sleep(50);
        }
        var thread = GetWindowThreadProcessId(target, out _);
        var nativeOk = TryReadGuiThread(thread, out var info);
        var focusOwnership = nativeOk ? OwnershipReason(info.Focus, target, processId) : "thread_unavailable";
        var caretOwnership = nativeOk ? OwnershipReason(info.Caret, target, processId) : "thread_unavailable";
        var focusOwned = focusOwnership == "owned";
        var caretOwned = caretOwnership == "owned";
        var native = new
        {
            status = nativeOk ? "available" : "unavailable",
            focusOwned,
            focusOwnership,
            focusHandle = focusOwned ? Handle(info.Focus) : null,
            focusClass = focusOwned ? Class(info.Focus) : null,
            caretOwned,
            caretOwnership,
            caretHandle = caretOwned ? Handle(info.Caret) : null,
            caretClass = caretOwned ? Class(info.Caret) : null,
            caretBlinkingFlag = caretOwned ? (uint?)(info.Flags & 0x00000001u) : null,
            // GUITHREADINFO provides this rectangle in the caret owner's client
            // coordinates. Preserve them for comparison with earlier reports.
            // Never expose geometry for a foreign owner.
            caretRectangleClient = caretOwned ? new
            {
                left = info.CaretRect.Left, top = info.CaretRect.Top,
                right = info.CaretRect.Right, bottom = info.CaretRect.Bottom
            } : null,
            caretCoordinateSpace = caretOwned ? "caret_owner_client_logical" : null
        };
        var caretHit = focusOwned && caretOwned ? ProbeCaretHit(target, processId, thread, info) : new { status = "caret_or_focus_not_owned" };
        var uia = Bounded(() => ProbeUia(target, processId));
        // A missing native focus handle does not establish that MSAA is missing.
        // The foreground root's client object can independently report accFocus.
        // Keep its origin explicit: a root/client response is not an editor match.
        var msaaSource = focusOwned ? "native_focus_client" : "foreground_root_client";
        var msaa = Bounded(() => ProbeMsaa(target, processId, focusOwned ? info.Focus : target));
        // Focus changed while a provider was answering: discard the whole snapshot.
        // These observations must never be mistaken for a transferable input target.
        if (!StillForeground(target, processId)) return new { schema = Schema, status = "focus_changed" };
        return new
        {
            schema = Schema, status = "captured", capturedAtUtc = DateTime.UtcNow,
            targetHandle = Handle(target), processId, native, uia, msaaSource, msaa, caretHit,
            limits = new { waitSeconds, captureAfterForegroundMs, foregroundSettleMilliseconds = ForegroundSettleMilliseconds, probeMilliseconds = ProbeMilliseconds, maximumRawNodes = MaximumRawNodes, maximumFocusDepth = MaximumFocusDepth }
        };
    }

    static object ProbeCaretHit(IntPtr target, uint processId, uint thread, GuiThreadInfo sample)
    {
        if (!IsSameCaretSample(target, processId, thread, sample)) return new { status = "caret_or_focus_changed" };

        NativePoint point;
        try
        {
            if (!TryMapCaretPoint(sample.Caret, sample.CaretRect, out point)) return new { status = "caret_point_unavailable" };
        }
        catch (EntryPointNotFoundException) { return new { status = "coordinate_conversion_unavailable" }; }

        object AtStablePoint(Func<NativePoint, object> probe)
        {
            if (!IsSameCaretSample(target, processId, thread, sample)) return new { status = "caret_or_focus_changed" };
            if (!TryMapCaretPoint(sample.Caret, sample.CaretRect, out var current) || current.X != point.X || current.Y != point.Y)
                return new { status = "caret_point_moved" };
            if (!BelongsToTarget(WindowFromPhysicalPoint(point), target, processId)) return new { status = "point_not_on_target" };
            var result = probe(point);
            if (!IsSameCaretSample(target, processId, thread, sample)) return new { status = "caret_or_focus_changed" };
            if (!TryMapCaretPoint(sample.Caret, sample.CaretRect, out current) || current.X != point.X || current.Y != point.Y)
                return new { status = "caret_point_moved" };
            return BelongsToTarget(WindowFromPhysicalPoint(point), target, processId) ? result : new { status = "point_not_on_target" };
        }

        var uia = Bounded(() => AtStablePoint(p => ProbeUiaCaretHit(target, processId, p)));
        var msaa = Bounded(() => AtStablePoint(p => ProbeMsaaCaretHit(target, processId, p)));
        if (!IsSameCaretSample(target, processId, thread, sample)) return new { status = "caret_or_focus_changed" };
        return new { status = "probed", pointSource = "owned_caret_center", pointCoordinateSpace = "physical_screen", uia, msaa };
    }

    static bool TryReadGuiThread(uint thread, out GuiThreadInfo info)
    {
        info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info);
    }

    static bool IsSameCaretSample(IntPtr target, uint processId, uint thread, GuiThreadInfo sample)
    {
        if ((sample.Flags & GuiMenuOrResize) != 0 || !StillForeground(target, processId) || !TryReadGuiThread(thread, out var current) ||
            (current.Flags & GuiMenuOrResize) != 0 || current.Focus != sample.Focus || current.Caret != sample.Caret ||
            !BelongsToTarget(current.Focus, target, processId) || !BelongsToTarget(current.Caret, target, processId)) return false;

        // The caret's visible bit changes as it blinks. Ownership and the client box must stay fixed.
        var a = sample.CaretRect;
        var b = current.CaretRect;
        return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
    }

    internal static (int X, int Y)? CaretSamplePoint(int left, int top, int right, int bottom)
    {
        if (left >= right || top >= bottom) return null;
        return ((int)(left + ((long)right - left - 1) / 2), (int)(top + ((long)bottom - top - 1) / 2));
    }

    static bool TryMapCaretPoint(IntPtr owner, NativeRect rect, out NativePoint point)
    {
        point = default;
        var center = CaretSamplePoint(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (center == null) return false;
        var context = GetWindowDpiAwarenessContext(owner);
        if (context == IntPtr.Zero) return false;
        var previous = SetThreadDpiAwarenessContext(context);
        if (previous == IntPtr.Zero) return false;
        try
        {
            // GetGUIThreadInfo uses the caret owner's logical client coordinates.
            // Map to that owner's logical screen space before converting to physical pixels.
            point = new NativePoint { X = center.Value.X, Y = center.Value.Y };
            if (!GetClientRect(owner, out var client) || point.X < client.Left || point.X >= client.Right ||
                point.Y < client.Top || point.Y >= client.Bottom || !ClientToScreen(owner, ref point)) return false;
        }
        finally { SetThreadDpiAwarenessContext(previous); }

        return LogicalToPhysicalPointForPerMonitorDPI(owner, ref point);
    }

    static object ProbeUiaCaretHit(IntPtr target, uint processId, NativePoint point)
    {
        var root = AutomationElement.FromHandle(target);
        var hit = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
        var typePath = new List<int>();
        var walker = TreeWalker.RawViewWalker;
        var current = hit;
        for (var depth = 0; current != null && depth < MaximumFocusDepth; depth++)
        {
            EnsureForeground(target, processId);
            var properties = current.Current;
            if (properties.ProcessId != (int)processId) return new { status = "element_not_owned" };
            if (properties.NativeWindowHandle != 0 && !BelongsToTarget(new IntPtr(properties.NativeWindowHandle), target, processId))
                return new { status = "element_not_owned" };
            typePath.Add(properties.ControlType.Id);
            if (Automation.Compare(current, root))
            {
                var hitProperties = hit.Current;
                var valueSupported = hit.TryGetCurrentPattern(ValuePattern.Pattern, out var value);
                return new
                {
                    status = "available",
                    controlType = hitProperties.ControlType.Id,
                    typePath,
                    focused = hitProperties.HasKeyboardFocus,
                    enabled = hitProperties.IsEnabled,
                    password = hitProperties.IsPassword,
                    valuePattern = valueSupported,
                    valueReadOnly = value is ValuePattern valuePattern ? (bool?)valuePattern.Current.IsReadOnly : null,
                    textPattern = hit.TryGetCurrentPattern(TextPattern.Pattern, out _)
                };
            }
            current = walker.GetParent(current);
        }
        return new { status = "root_not_confirmed" };
    }

    static object ProbeMsaaCaretHit(IntPtr target, uint processId, NativePoint point)
    {
        var result = AccessibleObjectFromPoint(point, out var hit, out var child);
        if (result < 0 || hit == null || child is not int id) return new { status = "unavailable", resultCode = result };
        if (WindowFromAccessibleObject(hit, out var hitWindow) < 0 || !BelongsToTarget(hitWindow, target, processId))
            return new { status = "element_not_owned" };

        int? role = hit.get_accRole(id) is int roleNumber ? roleNumber : null;
        int? state = hit.get_accState(id) is int stateNumber ? stateNumber : null;
        return new
        {
            status = "available",
            childId = id,
            role,
            state,
            textRole = role == AccessibleTextRole,
            readOnly = state.HasValue ? (bool?)((state.Value & AccessibleReadOnly) != 0) : null
        };
    }

    static object ProbeUia(IntPtr target, uint processId)
    {
        EnsureForeground(target, processId);
        var focused = AutomationElement.FocusedElement;
        int? focusedControlType = null;
        if (focused != null && focused.Current.ProcessId == (int)processId)
            focusedControlType = focused.Current.ControlType.Id;
        EnsureForeground(target, processId);
        var walker = TreeWalker.RawViewWalker;
        var root = AutomationElement.FromHandle(target);
        var current = walker.GetFirstChild(root);
        var count = 0;
        var parents = new System.Collections.Generic.Stack<AutomationElement>();
        while (current != null && count < MaximumRawNodes)
        {
            EnsureForeground(target, processId);
            count++;
            var child = walker.GetFirstChild(current);
            if (child != null)
            {
                parents.Push(current);
                current = child;
                continue;
            }
            var next = walker.GetNextSibling(current);
            while (next == null && parents.Count > 0) next = walker.GetNextSibling(parents.Pop());
            current = next;
        }
        EnsureForeground(target, processId);
        return new { status = "available", focusedControlType, rawDescendantCount = count, capped = current != null };
    }

    static object ProbeMsaa(IntPtr target, uint processId, IntPtr sourceWindow)
    {
        EnsureForeground(target, processId);
        if (!BelongsToTarget(sourceWindow, target, processId)) return new { status = "source_window_changed" };
        var iid = AccessibleId;
        var result = AccessibleObjectFromWindow(sourceWindow, ClientObject, ref iid, out var current);
        if (result < 0 || current == null) return new { status = "unavailable", resultCode = result };
        object childId = 0;
        for (var depth = 0; depth < MaximumFocusDepth; depth++)
        {
            EnsureForeground(target, processId);
            var focused = current.accFocus;
            if (focused is IAccessible child)
            {
                current = child;
                continue;
            }
            if (focused is not int id) return new { status = "no_focused_object" };
            childId = id;
            // Preserve the parent + child identifier pair. No child name or value
            // is requested, and the result is diagnostic metadata, never a paste target.
            var roleValue = current.get_accRole(childId);
            var stateValue = current.get_accState(childId);
            int? role = roleValue is int roleNumber ? roleNumber : null;
            int? state = stateValue is int stateNumber ? stateNumber : null;
            EnsureForeground(target, processId);
            return new { status = "available", depth, childId = id, role, state };
        }
        return new { status = "focus_depth_limit" };
    }

    static object Bounded(Func<object> action)
    {
        object result = new { status = "unavailable" };
        var worker = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception error) { result = new { status = "probe_failed", errorCode = error.HResult }; }
        }) { IsBackground = true, Name = "ReplyMate private focus diagnostic" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        // Provider calls cannot be safely aborted. Only this short-lived process
        // owns the background worker; App exits the process immediately after Run.
        return worker.Join(ProbeMilliseconds) ? result : new { status = "timeout" };
    }

    static bool StillForeground(IntPtr target, uint processId)
    {
        if (GetForegroundWindow() != target) return false;
        GetWindowThreadProcessId(target, out var owner);
        return owner == processId;
    }
    static void EnsureForeground(IntPtr target, uint processId)
    {
        if (!StillForeground(target, processId)) throw new InvalidOperationException();
    }
    static bool BelongsToTarget(IntPtr window, IntPtr target, uint processId) =>
        OwnershipReason(window, target, processId) == "owned";
    static string OwnershipReason(IntPtr window, IntPtr target, uint processId)
    {
        if (window == IntPtr.Zero) return "absent";
        GetWindowThreadProcessId(window, out var owner);
        if (owner == 0) return "unavailable";
        if (owner != processId) return "foreign_process";
        return GetAncestor(window, 2) == target ? "owned" : "different_root";
    }
    static string Handle(IntPtr window) => "0x" + window.ToInt64().ToString("X");
    static string Class(IntPtr window)
    {
        var value = new StringBuilder(128);
        GetClassName(window, value, value.Capacity);
        return value.ToString();
    }
}
