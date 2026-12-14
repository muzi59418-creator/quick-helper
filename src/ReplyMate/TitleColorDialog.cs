using System;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace ReplyMate;
internal static class TitleColorDialog
{
    private sealed class WindowOwner(Window owner) : Forms.IWin32Window
    {
        public IntPtr Handle { get; } = new WindowInteropHelper(owner).Handle;
    }

    internal static string? Pick(Window owner, string? current)
    {
        using var dialog = new Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.ColorTranslator.FromHtml(ReplyTitleColors.BackgroundHex(current) ?? "#FFFFFF")
        };
        if (dialog.ShowDialog(new WindowOwner(owner)) != Forms.DialogResult.OK) return null;
        var c = dialog.Color;
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }
}
