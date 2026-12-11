using ReplyMate;
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/dock", (int left, string side) =>
{
    var target = new PixelBox(Math.Clamp(left, 16, 746), 126, 528, 566);
    var dock = DockGeometry.Place(target, new PixelBox(0, 0, 1280, 800), 320, 566, side == "left" ? "left" : "right");
    return new { target = new {target.Left, target.Right}, dock = new {dock.Left, dock.Right} };
});
app.MapPost("/fill", async (FillRequest req) =>
{
    var tester = new DeliveryFixture { Available = req.Bound && !req.Minimized, Focused = req.Focused,
        Draft = req.Draft ?? "", ClipboardText = "您好，已收到。\n请告诉我预计参加人数，我来帮您确认方案。"};
    if (req.SwitchFocus) tester.OnFocusCheck = f => { if (f.FocusChecks >= 2) f.Focused = false; };
    if (req.ChangeClipboard) tester.VerifyClipboard = () => DeliveryChecks.EnsureClipboardUnchanged(7, 8);
    bool verified = false;
    string message;
    try
    {
        verified = await DeliveryWorkflow.Execute(tester.Port(), tester.ClipboardText, send:false);
        message = verified ? "草稿已核对 · 未发送" : "未确认填入结果";
    }
    catch (InvalidOperationException e) { message = e.Message; }
    return new { verified, message, tester.Draft, tester.PasteCount, tester.SendCount };
});
app.Run();
record FillRequest(bool Bound, bool Focused, bool Minimized, string? Draft, bool SwitchFocus, bool ChangeClipboard);
