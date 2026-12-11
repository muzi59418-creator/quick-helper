namespace ReplyMate;

// Keeps only coordinates and time; no input text. One local click enables at
// most one fill, and only a native, focused composer can confirm the click.
internal sealed class DraftClickIntent
{
    double x, y;
    long click = -1;
    bool confirmed;
    internal string DebugState => confirmed ? "已确认" : click < 0 ? "未记录点击" : "点击未落入已识别编辑框";
    internal bool NeedsProof => click >= 0 && !confirmed;
    internal bool IsConfirmed => confirmed;
    internal void Clear() { click = -1; confirmed = false; }
    internal void Observe(double x, double y, long at)
    { this.x = x; this.y = y; click = at; confirmed = false; }
    internal bool CanConfirm(double left,double top,double right,double bottom,long now) =>
        NeedsProof && now >= click && now - click <= 2_500 && x >= left && x < right && y >= top && y < bottom;
    internal bool Confirm(double left,double top,double right,double bottom,long now)
    {
        confirmed = CanConfirm(left,top,right,bottom,now);
        return confirmed;
    }
    internal bool Consume(long now)
    {
        bool accepted = confirmed && now >= click && now - click <= 12_000;
        Clear();
        return accepted;
    }
}
