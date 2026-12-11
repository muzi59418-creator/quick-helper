using System;
using System.Drawing;

namespace ReplyMate;
public readonly record struct PixelBox(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}
public sealed class DockWidthPreference
{
    public double Width { get; private set; }
    public bool IsUserMovingOrSizing { get; private set; }
    bool horizontalResize;
    double startingWidth;
    public DockWidthPreference(double width) => Width = width;
    public void BeginUserMoveOrResize(double actualWidth)
    {
        startingWidth = actualWidth;
        IsUserMovingOrSizing = true;
        horizontalResize = false;
    }
    public void ObserveSizingEdge(int edge)
    {
        // WMSZ_LEFT/RIGHT and the four corners; top/bottom alone must not adopt a clipped width.
        if (IsUserMovingOrSizing && edge is 1 or 2 or 4 or 5 or 7 or 8) horizontalResize = true;
    }
    public void EndUserMoveOrResize(double actualWidth)
    {
        // A corner drag can change only height. An unchanged visible width must not replace a wider preference.
        if (IsUserMovingOrSizing && horizontalResize && double.IsFinite(actualWidth) && actualWidth > 0 &&
            Math.Abs(actualWidth - startingWidth) >= 1)
            Width = Math.Clamp(actualWidth, 340, 700);
        IsUserMovingOrSizing = false; horizontalResize = false;
    }
}
public sealed class WindowHeightPreference
{
    public const double ExpandedMinimum = 600;
    public const double CollapsedHeight = 110;
    public double Height { get; private set; }
    double startingHeight;
    bool verticalResize;
    public WindowHeightPreference(double height) => Height = height;
    public void BeginUserMoveOrResize(double actualHeight)
    {
        startingHeight = actualHeight;
        verticalResize = false;
    }
    public void ObserveSizingEdge(int edge)
    {
        if (edge is >= 3 and <= 8) verticalResize = true;
    }
    public void EndUserMoveOrResize(double actualHeight, bool collapsed)
    {
        if (!collapsed && verticalResize && double.IsFinite(actualHeight) && actualHeight >= ExpandedMinimum &&
            Math.Abs(actualHeight - startingHeight) >= 1)
            Height = Math.Min(actualHeight, 1400);
        verticalResize = false;
    }
}
public static class DockGeometry
{
    // Derive every placement from the user's logical width, never the previous clamped pixel width.
    public static int VisibleWidth(double preferredWidth, double dpiScale, int horizontalInset) =>
        Math.Max(1, (int)Math.Round(preferredWidth * dpiScale, MidpointRounding.AwayFromZero) - horizontalInset);

    public static double FitMinimumHeight(double minimum, double dpiScale, int availablePixels) =>
        Math.Min(minimum, Math.Floor(availablePixels / dpiScale));

    public static int FitOuterHeight(double height, double dpiScale, int availablePixels) =>
        Math.Min(availablePixels, (int)Math.Round(height * dpiScale, MidpointRounding.AwayFromZero));

    // Leave the window size alone. If it cannot fit, its title bar stays at the work area's top.
    public static Point ClampWindowPosition(Point position, PixelBox workArea, int width, int height) => new(
        Math.Clamp(position.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - width)),
        Math.Clamp(position.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height)));

    // All arguments are physical pixels. Screen coordinates may be negative on secondary monitors.
    public static PixelBox Place(PixelBox target, PixelBox workArea, int width, int height, string side)
    {
        width = Math.Min(Math.Max(1,width),workArea.Width);
        height = Math.Min(Math.Max(1,height),workArea.Height);
        var x = side == "left" ? target.Left-width : target.Right;
        if (x+width > workArea.Right && target.Left-width >= workArea.Left) x = target.Left-width;
        if (x < workArea.Left && target.Right+width <= workArea.Right) x = target.Right;
        var position = ClampWindowPosition(new Point(x, target.Top), workArea, width, height);
        return new PixelBox(position.X,position.Y,width,height);
    }
}
