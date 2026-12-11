using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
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
    public TestChatWindow()
    {
        Title = "本地测试会话 · 不会发送给任何人"; Width = 630; Height = 700; Left = 80; Top = 100;
        var root = new DockPanel { Margin = new Thickness(20) }; Content = root;
        var head = new StackPanel(); DockPanel.SetDock(head,Dock.Top); root.Children.Add(head); head.Children.Add(new TextBlock { Text = "本地测试会话", FontSize = 24 }); head.Children.Add(Ui.Label("所有消息只显示在这个窗口，用于验收填入、发送、图片和文件。")); head.Children.Add(counter);
        var bottom = new StackPanel(); DockPanel.SetDock(bottom,Dock.Bottom); root.Children.Add(bottom); bottom.Children.Add(attachment); bottom.Children.Add(input); bottom.Children.Add(Ui.Button("发送到本地记录",Send,true)); root.Children.Add(history);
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
        counter.Text = "本地发送次数：" + count; input.Clear(); files.Clear(); attachment.Text = "尚无附件"; input.Focus();
    }
}
