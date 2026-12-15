using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ReplyMate;
public sealed class TestChatWindow : AppDialog
{
    readonly TextBox input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 100 };
    readonly ListBox history = new();
    readonly List<string> files = new();
    readonly TextBlock attachment = new() { Text = "尚无附件", Margin = new Thickness(5) };
    readonly TextBlock counter = new() { Text = "本地发送次数：0", Margin = new Thickness(5) };
    int count;
    internal bool HasPendingAttachments => files.Count > 0;
    internal bool ComposerFocused => IsVisible && IsActive && WindowState != WindowState.Minimized &&
        input.IsEnabled && !input.IsReadOnly && input.IsKeyboardFocused && Keyboard.Modifiers == ModifierKeys.None &&
        DesktopLink.GetForegroundWindow() == new System.Windows.Interop.WindowInteropHelper(this).Handle;
    internal long InputRevision { get; private set; }
    internal bool EmptyComposer => input.Text.Length == 0 && !HasPendingAttachments;

    // The local fixture owns its editor. Exercise the same checked delivery workflow
    // without touching the OS clipboard, reactivating a window or simulating Enter.
    internal Task<bool> SendLocalText(string text, Func<bool> current, Func<bool> focused)
    {
        return DeliveryWorkflow.Execute(new DeliveryPort {
            Available = current, CanActivateTarget = focused, Foreground = focused,
            ActivateTarget = () => Task.CompletedTask, Delay = _ => Task.CompletedTask,
            InputFocused = () => Task.FromResult(focused()),
            PrepareClipboard = () => Task.CompletedTask, VerifyClipboard = () => { },
            ReadDraft = () => Task.FromResult<string?>(input.Text),
            HasPendingAttachments = () => HasPendingAttachments,
            PasteAtEnd = () => {
                if (!current() || !focused() || !EmptyComposer)
                    throw new InvalidOperationException("输入框发生变化，未填入、未发送。");
                input.Text = text;
            },
            Send = () => {
                if (!current() || !focused()) throw new InvalidOperationException("输入框焦点已变化，未发送。");
                SendExactDraft(text);
            }
        },text,true);
    }

    internal void SendExactDraft(string? expectedText)
    {
        if (HasPendingAttachments || !DeliveryWorkflow.ExactDraft(input.Text,expectedText))
            throw new InvalidOperationException("待发送内容已变化，未发送。请核对输入框。");
        Send();
    }
    public TestChatWindow()
    {
        Title = "本地测试会话 · 不会发送给任何人"; Width = 630; Height = 700; Left = 80; Top = 100;
        var root = new DockPanel { Margin = new Thickness(20) }; Content = root;
        var head = new StackPanel(); DockPanel.SetDock(head,Dock.Top); root.Children.Add(head); head.Children.Add(new TextBlock { Text = "本地测试会话", FontSize = 24 }); head.Children.Add(Ui.Label("所有消息只显示在这个窗口，用于验收填入、发送、图片和文件。")); head.Children.Add(counter);
        var bottom = new StackPanel(); DockPanel.SetDock(bottom,Dock.Bottom); root.Children.Add(bottom); bottom.Children.Add(attachment); bottom.Children.Add(input); bottom.Children.Add(Ui.Button("发送到本地记录",Send,true)); root.Children.Add(history);
        input.LostKeyboardFocus += (_,_) => InputRevision++;
        input.TextChanged += (_,_) => InputRevision++;
        Deactivated += (_,_) => InputRevision++;
        AutomationProperties.SetName(input,"消息输入框"); AutomationProperties.SetAutomationId(input,"ReplyMateTestComposer");
        input.PreviewKeyDown += (_, e) => {
            // WPF TextBox disables its default Paste command for a file-only clipboard.
            // Chat composers commonly accept CF_HDROP on Ctrl+V, so handle that format here
            // to make the local test conversation a faithful attachment-paste target.
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                try
                {
                    var paths = Clipboard.GetFileDropList().Cast<string>().ToArray();
                    if (paths.Length > 0)
                    {
                        AcceptFiles(paths);
                        e.Handled = true;
                        return;
                    }
                }
                catch { }
            }
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { Send(); e.Handled = true; }
        };
        DataObject.AddPastingHandler(input, (_, e) => {
            if (e.DataObject.GetDataPresent(DataFormats.FileDrop))
            {
                var raw = e.DataObject.GetData(DataFormats.FileDrop);
                var paths = raw switch { string[] array => array, StringCollection collection => collection.Cast<string>().ToArray(), _ => Array.Empty<string>() };
                if (paths.Length > 0) { AcceptFiles(paths); e.CancelCommand(); }
            }
            else if (e.DataObject.GetDataPresent(DataFormats.Bitmap)) { files.Add("剪贴板图片"); attachment.Text = "已填入图片"; e.CancelCommand(); }
        });
        AllowDrop = true; DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) { files.AddRange(paths); attachment.Text = "已拖入附件：" + string.Join("、",files.Select(System.IO.Path.GetFileName)); } };
    }
    void AcceptFiles(IEnumerable<string> paths)
    {
        files.AddRange(paths);
        attachment.Text = "已填入附件：" + string.Join("、",files.Select(System.IO.Path.GetFileName));
    }
    void Send()
    {
        if (string.IsNullOrWhiteSpace(input.Text) && files.Count == 0) return;
        count++; history.Items.Add(new TextBlock { Text = $"第 {count} 条\n" + input.Text + (files.Count > 0 ? "\n附件：" + string.Join("、",files.Select(System.IO.Path.GetFileName)) : ""), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) });
        counter.Text = "本地发送次数：" + count; input.Clear(); files.Clear(); attachment.Text = "尚无附件";
        if (IsVisible) input.Focus();
    }
}
