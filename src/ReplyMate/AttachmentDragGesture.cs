using System;
using System.Windows;

namespace ReplyMate;

internal sealed class AttachmentDragGesture
{
    Point? pressedAt;
    int? pending;
    int nextRequest;

    public void Press(Point position)
    {
        Reset();
        pressedAt = position;
    }

    public void Reset()
    {
        pressedAt = null;
        pending = null;
    }

    public int? TryPrepare(Point position, bool ownsLeftPress)
    {
        if (!ownsLeftPress)
        {
            Reset();
            return null;
        }
        if (pressedAt is not { } start) return null;
        if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return null;

        pressedAt = null;
        return pending = ++nextRequest;
    }

    public bool TryStart(int request, bool ownsLeftPress)
    {
        if (pending != request) return false;
        Reset();
        return ownsLeftPress;
    }
}
