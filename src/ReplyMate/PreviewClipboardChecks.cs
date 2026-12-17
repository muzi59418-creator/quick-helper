using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace ReplyMate;

// The fixture uses real moveable global memory, but neither opens the Windows
// clipboard nor samples a screen, targets a window or injects keyboard input.
internal static class PreviewClipboardChecks
{
    const uint Html = 0xc003, Rtf = 0xc004;
    const string Sample = " https://example.invalid/annual?k=7\n合成演示  ";
    static void Check(bool value) { if (!value) throw new Exception("草稿剪贴板保护未通过"); }
    static byte[] U(string s) => Encoding.Unicode.GetBytes(s + "\0");
    static readonly string[] Names = { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory",
        "CanUploadToCloudClipboard", "HTML Format", "Rich Text Format", "UniformResourceLocatorW", "UniformResourceLocator", "PNG" };

    internal sealed class Fake : IDraftClipboard
    {
        readonly Guid testVersion=Guid.NewGuid();
        internal readonly Dictionary<uint,string> RegisteredNames=new();
        public nint Window => 7;
        public nint Owner { get; set; } = 11;
        internal nint? OwnerAfterClear;
        internal int OwnerProcess=101;
        public int ProcessOf(nint owner) => owner!=0 && owner==Owner ? OwnerProcess : 0;
        public uint Sequence { get; set; } = 10;
        public uint Register(string name) => (uint)(0xc000 + Array.IndexOf(Names,name));
        public string? RegisteredName(uint format) => RegisteredNames.GetValueOrDefault(format)
            ?? (format>=0xc000 && (format-0xc000)<Names.Length ? Names[format-0xc000] : null);
        internal DraftClipboardPermit? Permit(Func<bool>? enabled=null) =>
            DraftClipboardPermit.Capture(this,()=>enabled?.Invoke()!=false ? testVersion : null);
        public readonly Dictionary<uint,byte[]> Values = new();
        internal int Clears, Pasted, Opens, Reads;
        internal long Time;
        internal bool Locked, Fault, Stop, InFocus = true;
        internal Func<bool> VisibleCaret = () => true;
        internal Action? BeforeOpen, OnRead, AfterClose, OnWait, OnPaste, OnFormats, OnSafetyCheck;
        internal Func<uint,bool>? Reject, RejectRead;
        internal int BusyUntil;
        internal Fake(bool rich = true)
        {
            if (rich)
            {
                Values[Html] = Encoding.UTF8.GetBytes("<b>保留格式</b>\0");
                Values[Rtf] = Encoding.ASCII.GetBytes(@"{\rtf1\ansi demo}" + "\0");
                Values[0xc005] = U("https://example.invalid/");
                Values[0xc000] = new byte[] { 5, 4, 3, 2, 1 };
                Values[0xc001] = BitConverter.GetBytes(0);
                Values[0xc002] = BitConverter.GetBytes(1);
            }
            Values[13] = U("原始文本 🐑\r\n  ");
            Values[16] = BitConverter.GetBytes(0x804);
            Values[1] = Encoding.ASCII.GetBytes("raw ansi\0");
            Values[7] = Encoding.ASCII.GetBytes("raw oem\0");
        }
        public bool Open()
        {
            Check(!Locked);
            Opens++;
            BeforeOpen?.Invoke();
            if (Opens <= BusyUntil) return false;
            return Locked = true;
        }
        public bool Close()
        {
            Check(Locked);
            Locked = false;
            AfterClose?.Invoke();
            return true;
        }
        public uint[]? Formats(int maximum=IDraftClipboard.NormalFormatLimit)
        { Check(Locked); OnFormats?.Invoke(); return Values.Count<=maximum ? Values.Keys.ToArray() : null; }
        public byte[]? Read(uint id, int limit)
        {
            Check(Locked);
            Reads++;
            OnRead?.Invoke();
            return !Fault && RejectRead?.Invoke(id)!=true && Values.TryGetValue(id, out var data) && data.Length <= limit ? data.ToArray() : null;
        }
        public bool Empty() { Check(Locked); Values.Clear(); ++Clears; ++Sequence; Owner = OwnerAfterClear ?? Window; return true; }
        [DllImport("kernel32.dll")] static extern nint GlobalFree(nint h);
        public bool Put(uint id, nint block)
        {
            Check(Locked && block != 0);
            if (Reject?.Invoke(id) == true) return false;
            var bytes=DraftBlock.Copy(block,32 * 1024 * 1024);
            Check(bytes!=null);
            Values.Add(id,bytes!);
            Check(GlobalFree(block) == 0);
            Sequence++;
            return true;
        }
        internal Dictionary<uint,byte[]> Snapshot() => Values.ToDictionary(x=>x.Key,x=>x.Value.ToArray());
        internal bool Same(Dictionary<uint,byte[]> copy) =>
            Values.Keys.SequenceEqual(copy.Keys) && Values.All(p=>p.Value.SequenceEqual(copy[p.Key]));
        internal void ExternalCopy(bool sameOwner)
        {
            Values.Clear(); Values[13] = U("new");
            if (!sameOwner) Owner = 47;
            Sequence++;
        }
        internal string? Run(string sample = Sample,DraftClipboardPermit? permit=null,bool reacquiredCaret=false,bool freshTextEditor=false,Action<string>? diagnostic=null)
        {
            string? issue = PreviewClipboard.Paste(sample, this,
                () => { OnSafetyCheck?.Invoke(); return InFocus; }, () => VisibleCaret(), () => Stop,
                () =>
                {
                    Check(!Locked && PreviewClipboard.Active(Window));
                    ++Pasted;
                    Check(Values.Count == 4 && Values[0xc000].Length >= 16);
                    Check(Values[0xc001].All(b=>b==0) && Values[0xc002].All(b=>b==0));
                    var expected = U(sample.ReplaceLineEndings("\r\n"));
                    Check(Values[13].AsSpan().StartsWith(expected) && Values[13].Skip(expected.Length).All(b=>b==0));
                    OnPaste?.Invoke();
                },
                ms => { Check(!Locked); Time += ms; OnWait?.Invoke(); return Task.CompletedTask; },
                () => Time,permit,diagnostic,reacquiredCaret,freshTextEditor).GetAwaiter().GetResult();
            Check(!Locked && !PreviewClipboard.Active(Window));
            return issue;
        }
    }

    internal static void ReacquiredCaretBudget()
    {
        foreach(bool recovered in new[]{false,true})
        {
            var f=new Fake();
            var original=f.Snapshot();
            // First visible caret is at pre-stage. The following blink goes
            // dark through the original deadline, then reappears on the same
            // editor. Original policy must still decline. Valid returned
            // editor may dispatch once and restore every clipboard format.
            f.VisibleCaret=()=>f.Time is >=540 and <580 && f.Clears==0 || f.Time>=1000;
            var result=f.Run(reacquiredCaret:recovered);
            Check((result==null)==recovered && f.Pasted==(recovered ? 1 : 0) && f.Same(original));
        }
        var altered=new Fake();
        var saved=altered.Snapshot();
        altered.VisibleCaret=()=>altered.Time is >=540 and <580 && altered.Clears==0 || altered.Time>=1000;
        altered.OnWait=()=>{ if(altered.Time>=850) altered.InFocus=false; };
        Check(altered.Run(reacquiredCaret:true)!=null && altered.Pasted==0 && altered.Same(saved));

        var opaque=new Fake(false);
        const uint plainAlias=0xc810;
        opaque.RegisteredNames[plainAlias]="text/plain";
        opaque.Values[plainAlias]=U("不可恢复的旧副本");
        var originalOpaque=opaque.Snapshot();
        opaque.VisibleCaret=()=>opaque.Time>=590;
        Check(opaque.Run(permit:opaque.Permit(),reacquiredCaret:true)!=null &&
            opaque.Pasted==0 && opaque.Clears==0 && opaque.Same(originalOpaque));
    }

    internal static void OwnPureTextCopy()
    {
        const string source=" 合成🐑\r\nhttps://example.invalid/x?a=1&b=2\r尾行  \n";
        var f=new Fake(); // Opaque original: explicit user Copy may replace it, without reading it.
        string? Copy(Fake bus,string text=source,Func<bool>? still=null,Func<int,Task>? delay=null,Func<byte[],DraftBlock?>? prepare=null) =>
            OwnPlainTextClipboard.Write(text,bus,still ?? (()=>true),delay ?? (_=>Task.CompletedTask),prepare).GetAwaiter().GetResult();
        var expected=U(" 合成🐑\r\nhttps://example.invalid/x?a=1&b=2\r\n尾行  \r\n");
        Check(Copy(f)==null && f.Reads==0 && f.Clears==1 && f.Opens==1 && f.Owner==f.Window &&
            f.Values.Keys.SequenceEqual(new uint[]{13}) && f.Values[13].AsSpan().StartsWith(expected) &&
            f.Values[13].Skip(expected.Length).All(b=>b==0));
        var standard=f.Snapshot();
        Check(f.Run()==null && f.Pasted==1 && f.Same(standard));
        // Windows may expose automatically synthesized text/locale formats.
        f.Values.Add(1,Encoding.ASCII.GetBytes("synthesized ansi text\0"));
        f.Values.Add(7,Encoding.ASCII.GetBytes("synthesized oem text\0"));
        f.Values.Add(16,BitConverter.GetBytes(0x804));
        standard=f.Snapshot();
        Check(f.Run()==null && f.Pasted==2 && f.Same(standard));
        // A later third-party copy with a registered format is not treated
        // as ours; the unchanged consumer still refuses without reading it.
        f.ExternalCopy(false);
        f.Values.Add(0xc130,new byte[]{10,11,12});
        standard=f.Snapshot();
        int reads=f.Reads,clears=f.Clears;
        Check(f.Run()==PreviewClipboard.Unsupported && f.Pasted==2 && f.Reads==reads && f.Clears==clears && f.Same(standard));
    }

    internal static void OwnPureTextCopyGuard()
    {
        string? Copy(Fake bus,string text="合成",Func<bool>? still=null,Func<int,Task>? delay=null,Func<byte[],DraftBlock?>? prepare=null) =>
            OwnPlainTextClipboard.Write(text,bus,still ?? (()=>true),delay ?? (_=>Task.CompletedTask),prepare).GetAwaiter().GetResult();
        foreach(var invalid in new[]{"\0","前\0后","\ud800","",new string('\n',OwnPlainTextClipboard.MaxCodeUnits)})
        {
            var fake=new Fake();
            var original=fake.Snapshot();
            Check(Copy(fake,invalid)==OwnPlainTextClipboard.Invalid && fake.Clears==0 && fake.Opens==0 && fake.Same(original));
        }
        var shortage=new Fake();
        var before=shortage.Snapshot();
        Check(Copy(shortage,prepare:_=>null)==OwnPlainTextClipboard.Busy &&
            shortage.Opens==0 && shortage.Clears==0 && shortage.Same(before));
        bool waiting=true;
        var changed=new Fake {BusyUntil=1};
        Check(Copy(changed,delay:_=>{changed.ExternalCopy(false); return Task.CompletedTask;})==OwnPlainTextClipboard.Changed &&
            changed.Opens==1 && changed.Clears==0 && changed.Owner!=changed.Window && changed.Values[13].SequenceEqual(U("new")));
        var raced=new Fake();
        raced.BeforeOpen=()=>raced.ExternalCopy(true);
        Check(Copy(raced)==OwnPlainTextClipboard.Changed && !raced.Locked && raced.Clears==0 && raced.Values[13].SequenceEqual(U("new")));
        var cancelled=new Fake {BusyUntil=1};
        Check(Copy(cancelled,still:()=>waiting,delay:_=>{waiting=false; return Task.CompletedTask;})==OwnPlainTextClipboard.Cancelled &&
            cancelled.Opens==1 && cancelled.Clears==0);
        var busy=new Fake {BusyUntil=50};
        Check(Copy(busy)==OwnPlainTextClipboard.Busy && busy.Opens==8 && busy.Clears==0);
        var eventually=new Fake {BusyUntil=2};
        Check(Copy(eventually)==null && eventually.Opens==3 && eventually.Clears==1);
        var negative=new Fake {Reject=_=>true};
        Check(Copy(negative)==OwnPlainTextClipboard.TransferFailed && negative.Opens==1 && negative.Clears==1 && !negative.Locked);
        var noOwner=new Fake {OwnerAfterClear=0};
        Check(Copy(noOwner)==OwnPlainTextClipboard.TransferFailed && noOwner.Values.Count==0 &&
            noOwner.Opens==1 && noOwner.Clears==1 && !noOwner.Locked);

        // The exact same Entry instance can be edited while the clipboard is
        // busy. Reject both a later text edit and a now-mixed row that has the
        // same visible text; never replace the existing clipboard on retry.
        foreach(var at in new[]{"waiting","open","added-media","still-exact"})
        {
            var entry=new Entry { Parts=new(){new(){Text="原行内容 🐑"}} };
            string captured=entry.PlainText;
            var row=new Fake {BusyUntil=at=="waiting" || at=="added-media" || at=="still-exact" ? 1 : 0};
            var snapshot=row.Snapshot();
            if(at=="open") row.BeforeOpen=()=>entry.Parts[0].Text="原行在等待中被改";
            string? issue=Copy(row,captured,()=>OwnPlainTextClipboard.SourceStillMatches(entry,captured),_=>{
                if(at=="waiting") entry.Parts[0].Text="原行在等待中被改";
                if(at=="added-media") entry.Parts.Add(new(){Kind="image"});
                return Task.CompletedTask;
            });
            if(at=="still-exact")
                Check(issue==null && row.Opens==2 && row.Clears==1 && row.Values[13].AsSpan().StartsWith(U(captured)));
            else
                Check(issue==OwnPlainTextClipboard.Cancelled && row.Opens==1 && !row.Locked && row.Clears==0 && row.Same(snapshot));
        }
    }

    internal static void Notices()
    {
        var picture=new Entry{Parts=new(){new(){Kind="image"}}};
        var mixed=new Entry{Parts=new(){new(){Text="合成"},new(){Kind="image"}}};
        var blocked=PreviewClipboard.Unsupported;
        Check(WechatMixedDraft.Notice(picture,false,blocked).Contains("图片未填入、未发送"));
        Check(WechatMixedDraft.Notice(mixed,false,blocked).Contains("图文未填入、未发送"));
        Check(!WechatMixedDraft.Notice(picture,false,PreviewClipboard.RestoreIssue).Contains("未填入"));
        WechatMixedDraft.Part[] plan=[new("合成",null),new(null,[1])];
        var issue=WechatMixedDraft.FillOrdered(plan,()=>true,
            part=>Task.FromResult(part.Text!=null ? null : blocked)).GetAwaiter().GetResult();
        var result=WechatMixedDraft.Notice(mixed,false,issue);
        Check(result.Contains("第 2 段") && result.Contains("可能已填入") && result.Contains("未发送") &&
            !result.Contains("未填入") && !result.Contains("再试"));
    }

    static DraftClipboardPermit Personal(Fake f)
    {
        var key=Guid.NewGuid();
        return DraftClipboardPermit.CapturePersonalReplacement(f,true,false,()=>key)!;
    }

    internal static void FreshTextBlink(string text)
    {
        var f=new Fake(false);
        f.Values.Clear(); f.Values[15]=[1,2];
        var permit=Personal(f);
        // Two synthetic screen sample costs, one ordinary 530ms dark phase.
        // Staged by 330ms. The original policy exited at 870ms, just before
        // the next visible caret, after consuming the replacement permit.
        f.OnSafetyCheck=()=>f.Time+=45;
        f.VisibleCaret=()=>{f.Time+=75; return f.Time<360 || f.Time>=890;};
        var issue=f.Run(text,permit,freshTextEditor:WeChatDraftQa.FreshTextEditor(false,true,7));
        if(issue!=null) throw new InvalidOperationException(DraftClipboardPermit.Notice(issue+"，未填入、未发送。",issue,permit)+
            $" t={f.Time}ms; Pasted={f.Pasted}; Discarded={permit.Discarded}");
        Check(permit.Discarded && f.Pasted==1 && f.Clears==2 && !f.Locked && f.Values.Count==0);
    }

    internal static void Run(Action<string,Action> test)
    {
        foreach (var kind in new[]{"text","picture","mixed"})
        test("个人微信资料("+kind+")：无法备份时按本机授权兼容，无授权/换包/无光标不替换",()=>{
            foreach (var source in new[]{"too-many","ownerless-many","large-format","read-error","normal","outside-cap"})
            foreach (var mode in new[]{"approved","off","generic","revoked","changed","focus","after-swap-copy"})
            {
                var f=new Fake(false);
                if(source is "too-many" or "ownerless-many" or "outside-cap")
                {
                    // Unfamiliar registered IDs: never read older contents
                    // solely because its format list is enumerable.
                    for(uint key=0xc810;key<0xc810+(source=="outside-cap" ? 65 : 19);key++) f.Values[key]=[4,5];
                    f.OnRead=()=>Check(f.Clears>0);
                }
                if(source=="ownerless-many")f.Owner=0;
                if(source=="large-format") f.Values[1]=new byte[4*1024*1024+10];
                if(source=="read-error") f.RejectRead=id=>f.Clears==0 && id==1;
                var backup=f.Snapshot();
                Guid? token=mode=="off" ? null : Guid.NewGuid();
                var permit=mode=="generic" ? f.Permit() :
                    DraftClipboardPermit.CapturePersonalReplacement(f,true,false,()=>token);
                if(mode=="revoked") token=null;
                if(mode=="changed") f.Sequence++;
                if(mode=="focus")
                {
                    // Actual replacement still needs the last live caret under
                    // the original owner/sequence, not a read-only stage proof.
                    f.VisibleCaret=()=>!f.Locked;
                }
                if(mode=="after-swap-copy") f.AfterClose=()=>{if(f.Clears==1 && f.Opens>=2)f.ExternalCopy(true);};
                WechatMixedDraft.Part[] plan=kind=="mixed" ? [new(Sample,null),new(null,[1,2,3])] : [new(null,[1,2,3])];
                var issue=kind=="text" ? f.Run(Sample,permit,freshTextEditor:true) :
                    WechatMixedDraft.FillClipboard(plan,f,()=>f.InFocus,f.VisibleCaret,()=>true,()=>f.Stop,
                        ()=>f.Pasted++,ms=>{Check(!f.Locked);f.Time+=ms;return Task.CompletedTask;},
                        ()=>f.Time,permit).GetAwaiter().GetResult();
                bool convertible=source=="normal" || (kind!="text" && source=="large-format");
                bool beyond=source=="outside-cap";
                bool opt=mode=="approved";
                bool pasted=!beyond && (convertible ? mode is "approved" or "off" or "generic" or "focus" : opt);
                bool copied=mode=="after-swap-copy" && !beyond;
                bool clipboardOk=copied ? f.Clears==1 && f.Values.TryGetValue(13,out var copy) && copy.SequenceEqual(U("new")) :
                    pasted && !convertible ? permit?.Discarded==true && f.Values.Count==0 :
                        f.Same(backup) && permit?.Discarded!=true;
                if((issue==null)!=pasted || f.Pasted!=(pasted ? (kind=="mixed" ? 2 : 1):0) || f.Locked || !clipboardOk)
                    throw new InvalidOperationException($"{kind}/{source}/{mode}: {issue ?? "success"}; pasted={f.Pasted}, clears={f.Clears}, discarded={permit?.Discarded}");
            }
        });
        foreach (var kind in new[]{"text","picture","mixed"})
        test("微信重开后首击("+kind+")：相同首个目标可跨锁内光标闪烁，旧目标不能复用",()=>{
            foreach (var scene in new[]{"blink","replaced","hidden-and-returned","external-copy","opaque"})
            {
                var f=new Fake(false);
                if(scene=="opaque"){f.Values.Clear(); f.Values[15]=[1,2,3];}
                var original=f.Snapshot();
                var permit=Personal(f);
                var originalFrame=new TargetWindow((nint)7,87,"Weixin","微信","微信");
                var activeFrame=originalFrame;
                var state=new WeChatFrameCycle();
                var watch=new WeChatDraftQa.MixedWatch(7,11,false);
                bool blink=false;
                f.VisibleCaret=()=>!blink || f.Time>=90;
                f.OnRead=()=>{if(f.Clears==0)blink=true;}; // the original snapshot itself takes time
                if(scene=="opaque") f.OnFormats=()=>{if(f.Clears==0)blink=true;};
                bool Current()=>ReferenceEquals(originalFrame,activeFrame) && !watch.Cancelled;
                f.OnSafetyCheck=()=>f.InFocus=Current();
                bool intervened=false;
                f.OnWait=()=>{
                    if(intervened || f.Clears!=1 || f.Pasted>0)return;
                    intervened=true;
                    if(scene=="external-copy") f.ExternalCopy(true);
                    if(scene=="replaced") activeFrame=originalFrame with {Handle=9};
                    if(scene=="hidden-and-returned")
                    {
                        Check(state.Observe(originalFrame,false)==WeChatFrameTransition.Suspended);
                        watch.Cancel();
                        Check(state.Observe(originalFrame,true)==WeChatFrameTransition.Reopened);
                        activeFrame=originalFrame with {}; // same HWND and PID, new route reference
                    }
                };
                const string text="合成首条\n第二行";
                WechatMixedDraft.Part[] parts=kind=="mixed" ? [new(text,null),new(null,[1,2,3])] : [new(null,[1,2,3])];
                var issue=kind=="text" ? f.Run(text,permit,freshTextEditor:true) :
                    WechatMixedDraft.FillClipboard(parts,f,Current,f.VisibleCaret,()=>true,()=>false,
                        ()=>f.Pasted++,ms=>{Check(!f.Locked); f.Time+=ms; f.OnWait?.Invoke(); return Task.CompletedTask;},
                        ()=>f.Time,permit).GetAwaiter().GetResult();
                int wanted=scene=="blink" ? kind=="mixed" ? 2 : 1 : 0;
                if((issue==null)!=(scene=="blink") || f.Pasted!=wanted || f.Locked || permit.Discarded)
                    throw new InvalidOperationException($"{kind}/{scene}: {issue ?? "success"}; pastes={f.Pasted}, clears={f.Clears}.");
                if(scene=="opaque") Check(f.Clears==0 && f.Same(original));
                else if(scene=="external-copy") Check(f.Clears==1 && f.Values[13].SequenceEqual(U("new")));
                else Check(f.Same(original));
                if(scene is "replaced" or "hidden-and-returned")
                {
                    int submitted=0;
                    var pending=new WeChatArrowTrial.Pending(Current,()=>{submitted++;return WeChatArrowOutcome.Requested;});
                    pending.PrefillAccepted();
                    Check(pending.Finish(true,()=>true)==WeChatArrowOutcome.DraftOnly && submitted==0);
                }
            }
        });
        test("微信切聊：首条文字在换包后正常闪烁，仍应仅填一次",()=>FreshTextBlink("测试文字第一行\n第二行"));
        test("微信切聊：换包后仍须原会话、原包和实时光标，不放宽换包前时限",()=>{
            Check(!WeChatDraftQa.FreshTextEditor(true,true,7) && !WeChatDraftQa.FreshTextEditor(false,false,7) &&
                !WeChatDraftQa.FreshTextEditor(false,true,0));
            foreach (var source in new[]{"opaque","ownerless","ordinary","empty"})
            foreach (var scene in new[]{"fast","blink","changed","interrupted","copied","noCaret","expired","beforeSwap","finalSwitch"})
            {
                var f=new Fake(false);
                if(source!="ordinary") f.Values.Clear();
                if(source is "opaque" or "ownerless") f.Values[15]=[1,2];
                if(source=="ownerless") f.Owner=0;
                var permit=Personal(f);
                var old=f.Snapshot();
                bool stagingFailed=scene=="beforeSwap";
                if(stagingFailed) f.OnFormats=()=>{if(f.Clears==0)f.Time=851;};
                f.VisibleCaret=()=>{
                    if(f.Clears==0) return true;
                    if(scene=="fast") return true;
                    if(scene=="noCaret" || f.Time<1000) return false;
                    if(scene=="finalSwitch") f.InFocus=false;
                    return true;
                };
                f.AfterClose=()=>{if(f.Clears==1 && scene!="fast")f.Time=785;};
                f.OnWait=()=>{
                    if(f.Pasted!=0 || f.Clears!=1 || f.Time<850)return;
                    if(scene=="changed") f.InFocus=false;
                    if(scene=="interrupted") f.Stop=true;
                    if(scene=="copied") f.ExternalCopy(true);
                    if(scene=="expired") f.Time=1601;
                };
                var events=new List<string>();
                var issue=f.Run("合成文字\n下一行",permit,freshTextEditor:true,diagnostic:events.Add);
                if(scene=="expired") Check(events.Contains("ClipBudgetExceeded"));
                if(scene is "changed" or "finalSwitch") Check(events.Contains("ClipSessionLost"));
                if(scene=="noCaret") Check(events.Contains("ClipStagedCaretMissing"));
                var ok=scene is "fast" or "blink";
                Check((issue==null)==ok && f.Pasted==(ok ? 1:0) && !f.Locked);
                if(scene=="fast") Check(f.Time==450); // Only the existing post-paste settle, no new pre-delay.
                if(scene=="expired") Check(issue=="核对当前输入框超时");
                if(scene=="noCaret") Check(issue=="未能确认当前输入框光标");
                if(stagingFailed) Check(f.Clears==0 && !permit.Discarded && f.Same(old));
                else if(scene=="copied") Check(f.Clears==1 && f.Values[13].SequenceEqual(U("new")));
                else Check(f.Clears==2 && (permit.Discarded ? f.Values.Count==0 : f.Same(old)));
            }
        });
        test("微信切聊：暂存期间快速重复操作被挡，第一条结束后新手势立即可用",()=>{
            var f=new Fake(false);
            var original=f.Snapshot();
            var nested=new Fake(false);
            bool attempted=false;
            f.AfterClose=()=>{if(f.Clears==1)f.Time=780;};
            f.VisibleCaret=()=>f.Clears==0 || f.Time>=960;
            f.OnWait=()=>{
                if(attempted || f.Pasted!=0)return;
                attempted=true;
                var blocked=PreviewClipboard.Paste("另一条\n文字",nested,()=>true,()=>true,()=>false,()=>nested.Pasted++,
                    _=>Task.CompletedTask,()=>f.Time,freshTextEditor:true).GetAwaiter().GetResult();
                Check(blocked!=null && nested.Pasted==0 && nested.Clears==0 && PreviewClipboard.Active(f.Window));
            };
            Check(f.Run("第一行\n文字",freshTextEditor:true)==null && attempted && f.Pasted==1 && f.Same(original));
            Check(nested.Run("另一条\n文字",freshTextEditor:true)==null && nested.Pasted==1);
        });
        test("个人微信：填入和发送只在明确授权时弃用旧剪贴板，拒绝旧许可、撤销或复制变化",()=>{
            foreach(var mode in new[]{"off","ordinary","expired","changed","image","text","restorable","qa","other-app","focus"})
            {
                var f=new Fake();
                if (mode!="restorable")
                {
                    f.Values.Clear(); f.Values[15]=[1,2];
                    f.OnRead=()=>Check(f.Clears>0);
                }
                var original=f.Snapshot();
                Guid? token=mode=="off" ? null : Guid.NewGuid();
                var permit=mode=="ordinary" ? f.Permit() : DraftClipboardPermit.CapturePersonalReplacement(f,mode!="other-app",mode=="qa",()=>token);
                if(mode=="expired") token=null;
                if(mode=="changed") f.Sequence++;
                if(mode=="focus") f.InFocus=false;
                string? result=mode=="text" ? f.Run(permit:permit) :
                    PreviewClipboard.PasteMixedPart(null,[1,2,3],f,()=>f.InFocus,()=>true,()=>false,()=>f.Pasted++,
                        ms=>{f.Time+=ms;return Task.CompletedTask;},()=>f.Time,permit).GetAwaiter().GetResult();
                bool allowed=mode is "image" or "text" or "restorable";
                Check((result==null)==allowed && f.Pasted==(allowed ? 1 : 0) && !f.Locked);
                if (!allowed) Check(f.Clears==0 && f.Same(original));
                else if (mode=="restorable") Check(f.Same(original) && permit?.Discarded==false);
                else Check(permit?.Discarded==true);
            }
        });
        test("个人微信：空属主只有独立授权且序列和格式集合未变时才能替换",()=>{
            foreach(var mode in new[]{"stable","off","capture-empty","capture-zero","capture-busy","owner-change",
                "sequence-change","shape-change","last-shape-change","revoked","focus","owner-change-at-stage","media"})
            {
                var f=new Fake(false){Owner=0};
                Guid? token=mode=="off" ? null : Guid.NewGuid();
                if(mode=="capture-empty") f.Values.Clear();
                if(mode=="capture-zero") f.Sequence=0;
                if(mode=="capture-busy") f.BusyUntil=1;
                f.OnRead=()=>{if(mode!="capture-empty") Check(f.Clears>0);};
                var permit=DraftClipboardPermit.CapturePersonalReplacement(f,true,false,()=>token);
                if(mode=="owner-change") f.Owner=47;
                if(mode=="sequence-change") f.Sequence++;
                if(mode=="shape-change") f.Values[15]=[7];
                if(mode=="revoked") token=null;
                if(mode=="focus") f.InFocus=false;
                int formats=0;
                if(mode=="last-shape-change") f.OnFormats=()=>{if(++formats==3) f.Values[15]=[9];};
                if(mode=="owner-change-at-stage") f.OnFormats=()=>{f.Owner=19;};
                // A totally empty, zero-owner packet needs no replacement.
                if(mode is "capture-empty" or "capture-zero" or "capture-busy") { Check(permit==null); continue; }
                string? result=mode=="media"
                    ? PreviewClipboard.PasteMixedPart(null,[1,2,3],f,()=>f.InFocus,()=>true,()=>false,
                        ()=>f.Pasted++,ms=>{f.Time+=ms;return Task.CompletedTask;},()=>f.Time,permit).GetAwaiter().GetResult()
                    : f.Run(permit:permit);
                bool success=mode is "stable" or "media";
                Check((result==null)==success && f.Pasted==(success ? 1 : 0) &&
                    f.Clears==(success ? 2 : 0) && !f.Locked);
                Check(!success || permit!.Discarded);
            }
        });
        test("微信左箭头：本次输入的延迟时钟和可核实的移动不打断，其他按键仍停止",()=>{
            var first=new WeChatDraftQa.ArrowInputClock(90,1,(2,100));
            Check(first.Accept(90,()=>false) && first.Accept(100,()=>false) && first.Accept(101,()=>true));
            Check(!first.Accept(100,()=>false) && !first.Accept(102,()=>false));
            Check(!new WeChatDraftQa.ArrowInputClock(90,2,(2,100)).Accept(100,()=>false));
            Check(!new WeChatDraftQa.ArrowInputClock(101,1,(2,100)).Accept(100,()=>false));
            Check(new WeChatDraftQa.ArrowInputClock(uint.MaxValue,2,(3,3)).Accept(3,()=>false));
        });
        test("微信左箭头：只有同一输入框的同一已填图片能复用；不能重复粘贴或重发",()=>{
            var bounds=new DesktopLink.Rect {Left=10,Right=819,Top=77,Bottom=999};
            var area=WeChatDraftQa.ImageReceiptArea(792,944,699);
            Check(area.Left==320 && area.Left<332 && area.Right>531 && area.Top<707 && area.Bottom>790);
            Check(WeChatDraftQa.ImageReceiptArea(806,836,590).Left==305);
            WeChatDraftQa.ImageCue Snapshot(bool image,bool blink=false,int color=0x123456,bool wash=false,bool edited=false)
            {
                int stride=area.Width;
                var pixels=new int[stride*area.Height];
                Array.Fill(pixels,unchecked((int)(wash ? 0xfff1f2f3 : 0x00ffffff)));
                // Measured: left/right 332..531, top/bottom 707..790 in native window.
                if(image) for(int y=8;y<92;y++) Array.Fill(pixels,color,y*stride+12,200);
                if(blink) for(int y=6;y<92;y++) pixels[y*stride+214]=0x07c160;
                if(edited) for(int y=94;y<108;y++) pixels[y*stride+12]=0x181818;
                return WeChatDraftQa.ImageCue.FromPixels(pixels,stride,area.Height);
            }
            var before=Snapshot(false,true,wash:true); var after=Snapshot(true);
            Check(before.Empty && !after.Empty && after.Same(Snapshot(true,true,wash:true)) &&
                !after.Same(Snapshot(true,edited:true)) && !Snapshot(false,edited:true).Empty);
            var receipt=new WeChatDraftQa.StagedImage(7,11,13,bounds,[1],[2],before,after,1000);
            WeChatDraftQa.ImageAction Decide(WeChatDraftQa.ImageCue? current,int editor=13,byte source=2,byte title=1,long now=1010)=>
                receipt.Decide(7,11,editor,bounds,[title],[source],current,now);
            Check(Decide(Snapshot(true,true))==WeChatDraftQa.ImageAction.UseExisting);
            Check(Decide(before)==WeChatDraftQa.ImageAction.Paste && Decide(after,source:3)==WeChatDraftQa.ImageAction.Paste &&
                Decide(after,title:3)==WeChatDraftQa.ImageAction.Paste);
            Check(Decide(null)==WeChatDraftQa.ImageAction.Stop && Decide(after,editor:14)==WeChatDraftQa.ImageAction.Stop &&
                Decide(after,now:302000)==WeChatDraftQa.ImageAction.Stop &&
                Decide(Snapshot(true,false,0x163b70))==WeChatDraftQa.ImageAction.Stop);
            receipt.Requested=true;
            Check(Decide(after)==WeChatDraftQa.ImageAction.Stop && Decide(before)==WeChatDraftQa.ImageAction.Paste);
        });
        test("微信图片草稿：识别任意普通尺寸输入区旁的通长分隔线，不把文字或图片边缘当分隔线",()=>{
            const int stride=400,height=170;
            int[] Sample(int width,bool image=false,bool changedDivider=false,bool fakeDivider=false)
            {
                var pixels=new int[stride*height]; Array.Fill(pixels,0xf7f7f7);
                for(int y=0;y<height;y++)
                {
                    Array.Fill(pixels,changedDivider?0xf0f0f0:0xcdd0d1,y*stride,width);
                    if(!fakeDivider || y is >5 and <height-5)
                        pixels[y*stride+width]=changedDivider?0xf0f0f0:0xd6d6d6;
                    if(image && y is >=7 and <90) Array.Fill(pixels,0x1f5c4e,y*stride+width+10,150);
                }
                return pixels;
            }
            foreach(int left in new[]{3,9,17})
            {
                var before=WeChatDraftQa.ImageCue.FromPixels(Sample(left),stride,height);
                Check(before.Empty && before.Divider==left+1);
                var after=WeChatDraftQa.ImageCue.FromPixels(Sample(left,image:true),stride,height,before.Divider);
                var current=WeChatDraftQa.ImageCue.FromPixels(Sample(left,image:true,changedDivider:true),stride,height,before.Divider);
                Check(!after.Empty && after.Same(current));
            }
            var falseEdge=WeChatDraftQa.ImageCue.FromPixels(Sample(0,fakeDivider:true),stride,height);
            Check(!falseEdge.Empty && falseEdge.Divider==0);
        });
        test("微信图片草稿：内容小格解决边缘光标和渲染漂移，仍拒绝文字、第二张图片及像素大改",()=>{
            const int stride=448,height=176;
            WeChatDraftQa.ImageCue Frame(string kind)
            {
                var pixels=new int[stride*height]; Array.Fill(pixels,0xffffff);
                int color=kind=="settled" ? 0x2e876f : 0x2e856d;
                for(int y=8;y<92;y++) Array.Fill(pixels,color,y*stride+12,200);
                if(kind!="before")
                {
                    // Sitting directly beside the thumbnail. Use a partially
                    // antialiased green tint outside the old exact caret mask.
                    for(int y=7;y<93;y++) pixels[y*stride+214]=0x519b75;
                }
                if(kind=="text") for(int y=97;y<107;y++) Array.Fill(pixels,0x181818,y*stride+13,7);
                if(kind=="second") for(int y=100;y<148;y++) Array.Fill(pixels,0x1842a0,y*stride+12,198);
                if(kind=="different") for(int y=16;y<24;y++) Array.Fill(pixels,0x583d56,y*stride+24,12);
                return WeChatDraftQa.ImageCue.FromPixels(pixels,stride,height);
            }
            var original=Frame("before");
            var settled=Frame("settled");
            Check(original.Picture!=null && settled.Picture!=null && !original.Hash.SequenceEqual(settled.Hash) &&
                original.Same(settled) && !original.Same(Frame("text")) && !original.Same(Frame("second")) &&
                !original.Same(Frame("different")));
        });
        test("微信图片草稿：稀疏的浅色长宽比图片按真实来源验证，并拒绝额外内容",()=>{
            const int stride=448,height=176,x0=12,y0=8,w=200,h=134;
            // Synthetic, 20% foreground coverage. Independently placed
            // blocks require a full-card match; no real commercial asset.
            using var source=new System.Drawing.Bitmap(w,h);
            using(var gfx=System.Drawing.Graphics.FromImage(source))
            {
                gfx.Clear(System.Drawing.Color.FromArgb(254,249,239));
                using var red=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(197,62,43));
                using var dark=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(71,56,48));
                gfx.FillRectangle(red,10,7,175,7);
                gfx.FillRectangle(red,9,27,76,11);
                gfx.FillRectangle(red,105,27,74,11);
                gfx.FillRectangle(red,20,113,170,7);
                for(int row=0;row<5;row++)
                {
                    gfx.FillRectangle(dark,12,52+row*10,50,3);
                    gfx.FillRectangle(dark,111,52+row*10,68,3);
                }
            }
            using var png=new System.IO.MemoryStream();
            source.Save(png,System.Drawing.Imaging.ImageFormat.Png);
            var proof=WeChatDraftQa.PictureSource.FromPng(png.ToArray());
            Check(proof!=null);
            WeChatDraftQa.ImageCue Frame(string variant)
            {
                var pixels=new int[stride*height]; Array.Fill(pixels,0xf8f8f8);
                if(variant!="blank")
                    for(int y=0;y<h;y++)
                        for(int x=0;x<w;x++)
                        {
                            var p=source.GetPixel(x,y);
                            pixels[(y+y0)*stride+x+x0]=variant=="other" ? (p.B<<16)|(p.G<<8)|p.R : p.ToArgb();
                        }
                if(variant!="original")
                    for(int y=y0+7;y<y0+h;y++) pixels[y*stride+x0+w+1]=0x519b75;
                if(variant=="append") for(int y=151;y<163;y++) Array.Fill(pixels,0x252525,y*stride+12,10);
                if(variant=="duplicate") for(int y=40;y<120;y++) Array.Fill(pixels,0x95713e,y*stride+260,120);
                return WeChatDraftQa.ImageCue.FromPixels(pixels,stride,height,source:proof);
            }
            var staged=Frame("original");
            var ready=Frame("caret");
            Check(staged.SourceMatch!=null && ready.SourceMatch!=null &&
                !staged.Hash.SequenceEqual(ready.Hash) && staged.Same(ready));
            Check(Frame("blank").SourceMatch==null && Frame("other").SourceMatch==null &&
                Frame("append").SourceMatch==null && Frame("duplicate").SourceMatch==null);
        });
        static Fake WeChatMenuCopy()
        {
            var f=new Fake(false);
            f.Values[0xc110]=[11]; f.RegisteredNames[0xc110]="DataObject";
            f.Values[0xc111]=[22]; f.RegisteredNames[0xc111]="Ole Private Data";
            f.OnRead=()=>Check(f.Clears>0);
            return f;
        }
        test("同微信复制：真实暗亮切换出现后，截图延迟不能让较晚的有效光标采样失效", () => {
            foreach(var mode in new[]{"stable","lostFocus","shortOn","late"})
            {
                var f=WeChatMenuCopy();
                Guid enabled=Guid.NewGuid();
                var permit=DraftClipboardPermit.CaptureForWeChat(f,101,()=>enabled,()=>null);
                f.OnSafetyCheck=()=>{f.Time+=68;if(mode=="lostFocus" && f.Time>1120)f.InFocus=false;};
                f.VisibleCaret=()=> f.Time<258 ||
                    f.Time>= (mode=="late" ? 1320 : 846) && f.Time<(mode=="shortOn" ? 956 : 1360);
                var result=f.Run(permit:permit);
                if(mode=="stable") Check(result==null && f.Pasted==1 && permit?.Discarded==true && f.Clears==2);
                else Check(result!=null && f.Pasted==0 && permit?.Discarded==false && f.Clears==0 && f.Reads==0);
            }
        });
        test("微信复制专用许可：同进程、原格式、会话和最新光标均核对后才尝试填入一次", () => {
            foreach (var mode in new[]{"default","foreign","noOwner","extra","stale","shapeDrift","pidDrift",
                "revoked","lostFocus","alwaysVisible","tooLate","success","newCopy","lostAfterClear","cleanupAfterClear"})
            {
                var f=WeChatMenuCopy();
                if (mode=="foreign") f.OwnerProcess=102;
                if (mode=="noOwner") f.Owner=0;
                if (mode=="extra") { f.Values[0xc112]=[33]; f.RegisteredNames[0xc112]="PNG"; }
                Guid? token=mode=="default" ? null : Guid.NewGuid();
                var permit=DraftClipboardPermit.CaptureForWeChat(f,101,()=>token,()=>null);
                var original=f.Snapshot();
                Check(f.Reads==0 && f.Clears==0 && f.Pasted==0);
                f.VisibleCaret=()=> mode=="alwaysVisible" || f.Time<60 || f.Time>=(mode=="tooLate" ? 1380 : 1050);
                if(mode=="stale") f.Sequence++;
                f.OnWait=()=>{
                    if(f.Clears!=0 || f.Time<100) return;
                    if (mode=="pidDrift") f.OwnerProcess=102;
                    if (mode=="revoked") { token=null; token=Guid.NewGuid(); }
                    if (mode=="lostFocus") f.InFocus=false;
                };
                int observations=0;
                if(mode=="shapeDrift") f.OnFormats=()=>{
                    if (f.Clears!=0 || f.Time<1050 || ++observations!=3) return;
                    f.Values[0xc112]=[33]; f.RegisteredNames[0xc112]="FileContents";
                };
                if(mode=="newCopy") f.OnPaste=()=>f.ExternalCopy(false);
                if(mode is "lostAfterClear" or "cleanupAfterClear") f.AfterClose=()=>{
                    if(f.Clears!=1) return;
                    f.InFocus=false;
                    if(mode=="cleanupAfterClear" && f.Values.Count==4 && f.Opens>=4) f.BusyUntil=1000;
                };
                var result=f.Run("操作指南：\nhttps://example.invalid/guide",permit);
                if(mode=="success")
                    Check(result==null && f.Pasted==1 && f.Values.Count==0 && permit?.Discarded==true && f.Time>=1500);
                else if(mode=="newCopy")
                    Check(result==PreviewClipboard.ChangedAfterPaste && f.Pasted==1 && f.Clears==1 &&
                        f.Values[13].SequenceEqual(U("new")));
                else if(mode is "lostAfterClear" or "cleanupAfterClear")
                {
                    Check(result!=null && f.Pasted==0 && permit?.Discarded==true &&
                        !WeChatQaClipboard.Unconfirmed(result) &&
                        DraftClipboardPermit.Notice("未填入、未发送。",result,permit).Contains("已丢弃"));
                    if(mode=="lostAfterClear") Check(f.Clears==2 && f.Values.Count==0);
                    else Check(f.Clears==1 && result==PreviewClipboard.CleanupIssueNotDispatched);
                }
                else
                    Check(result!=null && f.Clears==0 && f.Pasted==0 && f.Reads==0 &&
                        permit?.Discarded!=true && (mode=="shapeDrift" ? f.Values.ContainsKey(0xc112) : f.Same(original)));
            }
        });
        test("微信复制专用许可：图文首段不使用纯文字的覆盖许可，不产生部分草稿", () => {
            var f=WeChatMenuCopy();
            Guid enabled=Guid.NewGuid();
            var permit=DraftClipboardPermit.CaptureForWeChat(f,101,()=>enabled,()=>null);
            var parts=new WechatMixedDraft.Part[] {new("文字开头\n",null),new(null,[1,2,3]),new("\n文字结尾",null)};
            var original=f.Snapshot();
            bool Caret()=>f.Time<60 || f.Time>=1050;
            var issue=WechatMixedDraft.FillClipboard(parts,f,()=>true,Caret,()=>true,()=>false,
                ()=>{
                    var part=parts[f.Pasted++];
                    Check(part.Text!=null ? f.Values[13].AsSpan().StartsWith(U(part.Text.ReplaceLineEndings("\r\n"))) :
                        f.Values[f.Register("PNG")].AsSpan().StartsWith(part.Png));
                },ms=>{f.Time+=ms;return Task.CompletedTask;},()=>f.Time,permit).GetAwaiter().GetResult();
            Check(issue==PreviewClipboard.Unsupported && f.Pasted==0 && f.Clears==0 && f.Reads==0 &&
                f.Same(original) && permit?.Discarded==false);
        });
        test("微信图文保存的段落结构转为纯 Unicode 换行；不添加多余的空行或改纯图", () => {
            var img=new ContentPart {Kind="image"};
            var legacy=new ContentPart[] {new(){Text="甲\n乙\n"},img,new(){Text="\n丙"}};
            Check(WechatMixedDraft.WithParagraphs(legacy,[new("甲\n乙\n",null),new(null,[1]),new("\n丙",null)])
                .Select(p=>p.Text).SequenceEqual(new string?[]{"甲\n乙\n",null,"\n丙"}));
            var explicitDraft=new ContentPart[] {new(){Text="甲\n乙\n"},new(){Kind="image",ParagraphBreaksBefore=0},
                new(){Kind="image",ParagraphBreaksBefore=2},new(){Text="丙",ParagraphBreaksBefore=1}};
            Check(WechatMixedDraft.WithParagraphs(explicitDraft,[new("甲\n乙\n",null),new(null,[1]),new(null,[2]),new("丙",null)])
                .Select(p=>p.Text).SequenceEqual(new string?[]{"甲\n乙\n",null,"\n\n",null,"\n丙"}));
            Check(WechatMixedDraft.WithParagraphs([img],[new(null,[1])]).Count==1);
            var f=new Fake(false); var snapshot=f.Snapshot();
            Check(PreviewClipboard.PasteMixedPart("\n\n",null,f,()=>true,()=>true,()=>false,()=>{
                Check(f.Values[13].AsSpan().StartsWith(U("\r\n\r\n"))); f.Pasted++;
            },_=>Task.CompletedTask,()=>0).GetAwaiter().GetResult()==null && f.Pasted==1 && f.Same(snapshot));
            Check(f.Run("\n\n")!=null && f.Pasted==1 && f.Same(snapshot));
        });
        static Fake PrivateText()
        {
            var f=new Fake(false);
            f.Values[0xc100]=[65,0];
            f.RegisteredNames[0xc100]="text/plain;charset=utf-8";
            f.OnRead=()=>Check(f.Clears>0); // No data reads from the original private provider.
            f.VisibleCaret=()=>f.Time<45 || f.Time>=90;
            return f;
        }
        test("兼容模式只允许明确标作普通文本的伴随格式，虚拟文件、图像和未知 OLE 格式不读取、不覆盖", () => {
            foreach (string? extra in new string?[]{"PNG","FileGroupDescriptorW","FileContents","DataObject",
                "Ole Private Data","HTML Format","Rich Text Format","WeChat unknown registered transport",
                "text/plain;extra=opaque",null})
            {
                var f=PrivateText();
                f.Values[0xc101]=[22,33];
                if(extra!=null) f.RegisteredNames[0xc101]=extra;
                var old=f.Snapshot();
                var permit=f.Permit()!;
                Check(f.Run(permit:permit)==PreviewClipboard.Unsupported && !permit.Discarded &&
                    f.Same(old) && f.Reads==0 && f.Clears==0 && f.Pasted==0);
            }
        });
        test("撤销兼容模式后原手势失效；同窗口、同内容、先关后开也不能重复使用旧许可", () => {
            foreach (bool reopen in new[]{false,true})
            {
                var f=PrivateText();
                Guid? token=Guid.NewGuid();
                var oldPermit=DraftClipboardPermit.Capture(f,()=>token)!;
                var old=f.Snapshot();
                f.BeforeOpen=()=>{token=null;if(reopen) token=Guid.NewGuid();};
                Check(f.Run(permit:oldPermit)!=null && !oldPermit.Discarded && f.Clears==0 && f.Pasted==0 && f.Same(old));
                f.BeforeOpen=null;
                var newPermit=DraftClipboardPermit.Capture(f,()=>token);
                if(reopen) Check(newPermit!=null && f.Run(permit:newPermit)==null && newPermit.Discarded && f.Pasted==1);
                else Check(newPermit==null && f.Same(old));
            }
        });
        test("微信剪贴板兼容：同一目录同一设置，换安装独立，开启需明确确认，不随资料导出", () => {
            var key=DraftClipboardConsent.ValueName(@"D:\fixture\app");
            Check(key==DraftClipboardConsent.ValueName(@"d:\fixture\APP\"));
            Check(key!=DraftClipboardConsent.ValueName(@"D:\fixture2\app"));
            Check(key!=DraftClipboardConsent.ValueName(@"D:\fixture\app",allowSameWeChatSession:true));
            Check(!System.Text.Json.JsonSerializer.Serialize(new Preferences()).Contains("Clipboard"));
            bool Denied()=>throw new Exception("不应弹窗");
            Check(DraftClipboardConsent.ConfirmChange(false,false,Denied));
            Check(DraftClipboardConsent.ConfirmChange(true,false,Denied));
            Check(DraftClipboardConsent.ConfirmChange(true,true,Denied));
            Check(!DraftClipboardConsent.ConfirmChange(false,true,()=>false));
            Check(DraftClipboardConsent.ConfirmChange(false,true,()=>true));
        });
        test("微信私有文字剪贴板：默认保留，明确允许才填入多行链接一次并清除临时内容", () => {
            foreach(bool enabled in new[]{false,true})
            {
                var f=PrivateText(); var snapshot=f.Snapshot();
                var permit=f.Permit(()=>enabled);
                var issue=f.Run("数字抽奖配置指南如下\nhttps://example.invalid/page",permit);
                var notice=DraftClipboardPermit.Notice("未发送",issue,permit);
                if(!enabled) Check(issue==PreviewClipboard.Unsupported && f.Pasted==0 && f.Clears==0 &&
                    f.Reads==0 && f.Same(snapshot) && notice.Contains("保") && !notice.Contains("已丢弃"));
                else Check(issue==null && f.Pasted==1 && f.Clears==2 && f.Values.Count==0 &&
                    permit?.Discarded==true && notice.Contains("已丢弃") && notice.Contains("未发送"));
            }
        });
        test("微信私有文字剪贴板：图文入口从多行到图片再到结尾，许可仅第一段使用", () => {
            foreach(string mode in new[]{"protected","allowed","switch","copy","copyBeforeSecond","sameOwnerBeforeSecond","stale"})
            {
                var f=PrivateText();
                var permit=f.Permit(()=>mode!="protected");
                var original=f.Snapshot();
                if (mode=="stale") f.Sequence++;
                var plan=new WechatMixedDraft.Part[] { new("开通项目\n1、示例",null),new(null,[137,80,78,71]),new("2、其他\n3、说明",null) };
                var issue=WechatMixedDraft.FillClipboard(plan,f,()=>f.InFocus,()=>true,()=>true,()=>false,()=>{
                    Check(!f.Locked && f.Pasted<3 && !f.Values.ContainsKey(0xc100));
                    var part=plan[f.Pasted++];
                    if (part.Png!=null) Check(f.Values[f.Register("PNG")].AsSpan().StartsWith(part.Png));
                    else Check(f.Values[13].AsSpan().StartsWith(U(part.Text!.ReplaceLineEndings("\r\n"))));
                    if (mode=="switch") f.InFocus=false;
                    if (mode=="copy") f.ExternalCopy(false);
                },ms=>{
                    Check(!f.Locked); f.Time+=ms;
                    if (mode is "copyBeforeSecond" or "sameOwnerBeforeSecond")
                        f.AfterClose=()=>{ if (f.Opens==3) f.ExternalCopy(mode=="sameOwnerBeforeSecond"); };
                    return Task.CompletedTask;
                },()=>f.Time,permit).GetAwaiter().GetResult();
                if (mode is "protected" or "stale")
                    Check(issue!=null && f.Pasted==0 && f.Clears==0 && f.Reads==0 && f.Same(original));
                else if (mode=="allowed")
                    Check(issue==null && f.Pasted==3 && f.Clears==6 && f.Values.Count==0 && permit?.Discarded==true);
                else Check(issue!=null && f.Pasted==1 &&
                    (mode=="switch" ? f.Values.Count==0 : f.Values[13].SequenceEqual(U("new"))));
            }
        });
        test("混合图文：未知 OLE、虚拟附件、文件列表或混有图片的不可核对内容不写剪贴板", () => {
            foreach (var scene in new[]{"ole","virtual","fileDrop","imageAndOpaque"})
            {
                var f=PrivateText();
                switch(scene)
                {
                    case "ole":
                        f.Values[0xc101]=[1];
                        f.RegisteredNames[0xc101]="Ole Private Data";
                        break;
                    case "virtual":
                        f.Values[0xc101]=[2];
                        f.RegisteredNames[0xc101]="FileGroupDescriptorW";
                        break;
                    case "fileDrop": f.Values[15]=[1]; break;
                    case "imageAndOpaque":
                        f.Values[8]=[1];
                        f.Values[0xc101]=[2];
                        break;
                }
                var saved=f.Snapshot();
                var permit=f.Permit()!;
                var plan=new WechatMixedDraft.Part[] {new("文字开头",null),new(null,[137,80,78,71]),new("文字结尾",null)};
                var issue=WechatMixedDraft.FillClipboard(plan,f,()=>true,()=>true,()=>true,()=>false,
                    ()=>f.Pasted++,ms=>{f.Time+=ms;return Task.CompletedTask;},()=>f.Time,permit).GetAwaiter().GetResult();
                Check(issue==PreviewClipboard.Unsupported && !permit.Discarded && f.Clears==0 &&
                    f.Reads==0 && f.Pasted==0 && f.Same(saved));
            }
        });
        test("微信兼容多行：不可还原的剪贴板只有近期光标重新亮起并稳定后才能暂存", () => {
            foreach(string mode in new[]{"stable","alwaysOn","hidden","late","unstable","focus","earlyCancel",
                "newCopy","afterStage","expiredAfterStage","finalCaretLost","lateCancel","lateFocus","revoked","revokedAtClear","deadlineAtClear","focusAtClear","reopenedAtClear"})
            {
                var f=PrivateText();
                bool enabled=true,lastOpticalRead=false;
                Guid? activation=Guid.NewGuid();
                var permit=DraftClipboardPermit.Capture(f,()=>{
                    if(mode=="deadlineAtClear" && lastOpticalRead) f.Time=850;
                    if(mode=="focusAtClear" && lastOpticalRead) f.InFocus=false;
                    return enabled ? activation : null;
                })!;
                var before=f.Snapshot();
                int stagedCaretSamples=0;
                f.VisibleCaret=()=>{
                    if (f.Locked && f.Clears==0 && f.Time>=140)
                    {
                        lastOpticalRead=true;
                        if (mode=="revokedAtClear") enabled=false;
                        if (mode=="reopenedAtClear")
                        {
                            activation=null;
                            activation=Guid.NewGuid();
                        }
                    }
                    return mode switch {
                        "alwaysOn"=>true,"hidden"=>false,"late"=>f.Time<45 || f.Time>=650,
                        "unstable"=>f.Time<45 || f.Time is 105 or 175 or 245 or 315,
                        "afterStage"=>f.Clears==0 && (f.Time<45 || f.Time>=90),
                        "finalCaretLost"=>f.Clears==0 ? (f.Time<45 || f.Time>=90) : stagedCaretSamples++==0,
                        _=>f.Time<45 || f.Time>=90
                    };
                };
                f.OnWait=()=>{
                    if(f.Clears!=0 || f.Time<70) return;
                    if(mode=="focus") f.InFocus=false;
                    if(mode=="earlyCancel") f.Stop=true;
                    if(mode=="newCopy") f.ExternalCopy(true);
                    if(mode=="revoked") enabled=false;
                };
                f.AfterClose=()=>{
                    if(f.Clears!=1) return;
                    if(mode=="expiredAfterStage") f.Time=851;
                    if(mode=="lateCancel") f.Stop=true;
                    if(mode=="lateFocus") f.InFocus=false;
                };
                var issue=f.Run("活动配置\nhttps://example.invalid/guide",permit);
                bool filled=mode=="stable";
                bool staged=filled || mode is "afterStage" or "expiredAfterStage" or "finalCaretLost" or "lateCancel" or "lateFocus";
                Check((issue==null)==filled && f.Pasted==(filled ? 1 : 0) && !f.Locked);
                Check(permit.Discarded==staged && f.Clears==(staged ? 2 : 0));
                if(mode=="newCopy") Check(f.Values[13].SequenceEqual(U("new")));
                else if(!staged) Check(f.Same(before) && f.Reads==0);
                else Check(f.Values.Count==0);
            }
        });
        test("微信剪贴板兼容：兼容模式仍恢复可备份文字，文件、位图、无主和读取异常不破坏", () => {
            foreach(string mode in new[]{"supported","files","bitmap","unknownOnly","noOwner","badRead","busy"})
            {
                var f=mode is "supported" or "badRead" ? new Fake() : PrivateText();
                if(mode=="files") f.Values[15]=[1];
                if(mode=="bitmap") f.Values[8]=[1];
                if(mode=="unknownOnly") f.Values.Remove(13);
                if(mode=="noOwner") f.Owner=0;
                if(mode=="badRead") f.Fault=true;
                if(mode=="busy") f.BusyUntil=1;
                var old=f.Snapshot();
                var permit=f.Permit();
                var issue=f.Run(permit:permit);
                Check(f.Same(old) && permit?.Discarded!=true);
                if(mode=="supported") Check(issue==null && f.Pasted==1 && f.Clears==2);
                else Check(issue!=null && f.Clears==0 && f.Pasted==0);
            }
        });
        test("微信剪贴板兼容：权限撤回、同进程新复制、会话改变、失焦和抢占时立即停用", () => {
            foreach(string reason in new[]{"revoke","same","owner","lost","stop","change","during","failed","cleanup"})
            {
                var f=PrivateText(); bool enabled=true;
                var permit=f.Permit(()=>enabled)!;
                if(reason=="same") f.Sequence++;
                if(reason=="owner") f.Owner++;
                f.BeforeOpen=()=>{
                    if(reason=="revoke") enabled=false;
                    if(reason=="lost") f.InFocus=false;
                    if(reason=="stop") f.Stop=true;
                    if(reason=="change") f.Sequence++;
                };
                if(reason=="during") f.OnPaste=()=>f.ExternalCopy(true);
                if(reason=="failed") f.Reject=id=>id==13;
                if(reason=="cleanup") f.OnPaste=()=>f.BusyUntil=100;
                var issue=f.Run(permit:permit);
                Check(issue!=null);
                if(reason=="failed") Check(f.Clears==2 && f.Pasted==0 && permit.Discarded && f.Values.Count==0);
                else if(reason=="during") Check(f.Pasted==1 && f.Clears==1 && f.Values[13].SequenceEqual(U("new")));
                else if(reason=="cleanup") Check(issue==PreviewClipboard.CleanupIssue && f.Pasted==1 && permit.Discarded);
                else Check(f.Clears==0 && f.Pasted==0 && !permit.Discarded);
            }
        });
        test("微信整段草稿：链接、五行中文、空行及表情一次粘贴，原格式按序逐字节恢复", () => {
            foreach (var input in new[] { Sample, "演示：\n1、第一项\r\n2、第二项\n3、第三项\r4、第四项",
                "甲\n\n乙\t丙🙂\n", "单行中文", " 🐑 " })
            foreach (bool rich in new[] { true, false })
            {
                var f = new Fake(rich);
                var snapshot = f.Snapshot();
                f.VisibleCaret = () => f.Time >= 90;
                var issue = f.Run(input);
                Check(issue == null && f.Pasted == 1 && f.Time == 540 && f.Clears == 2 && f.Same(snapshot));
            }
            var empty = new Fake { Owner = 0 };
            empty.Values.Clear();
            Check(empty.Run() == null && empty.Pasted == 1 && empty.Values.Count == 0);
        });
        test("微信整段草稿：普通截图后填入多行；混入任一未知格式、畸形或换源均不覆盖", () => {
            Fake Packet(uint kind,int width=2,int height=1)
            {
                var f=new Fake(false);
                f.Values.Clear();
                int header=kind==8 ? 40 : 124;
                var bytes=new byte[header+width*height*4];
                BitConverter.GetBytes(header).CopyTo(bytes,0);
                BitConverter.GetBytes(width).CopyTo(bytes,4);
                BitConverter.GetBytes(-height).CopyTo(bytes,8);
                bytes[12]=1; bytes[14]=32; bytes[header]=0x6a; bytes[header+7]=0xc2;
                f.Values.Add(kind,bytes);
                f.Values.Add(f.Register("CanIncludeInClipboardHistory"),new byte[4]);
                return f;
            }
            var full=Packet(8,1920,1080);
            var oldScreen=full.Snapshot();
            Check(full.Run()==null && full.Pasted==1 && full.Same(oldScreen));
            foreach(uint kind in new uint[]{8,17})
            {
                var f=Packet(kind);
                var old=f.Snapshot();
                Check(f.Run("第一行\n第二行🙂")==null && f.Pasted==1 && f.Same(old));
                foreach(uint extra in new uint[]{13,15,0xc101,0xc102,0x201})
                {
                    var incompatible=Packet(kind);
                    incompatible.Values[extra]=new byte[4];
                    Check(incompatible.Run()==PreviewClipboard.Unsupported && incompatible.Clears==0 &&
                        incompatible.Reads==0 && incompatible.Pasted==0);
                }
                foreach(var offset in new[]{0,4,12,14,16,32})
                {
                    var bad=Packet(kind); bad.Values[kind][offset]=0x7f;
                    Check(bad.Run()==PreviewClipboard.Unsupported && bad.Clears==0 && bad.Pasted==0);
                }
                var badPng=Packet(kind);
                badPng.Values[badPng.Register("PNG")]=new byte[40];
                Check(badPng.Run()==PreviewClipboard.Unsupported && badPng.Clears==0 && badPng.Pasted==0);
                var copied=Packet(kind);
                copied.OnPaste=()=>copied.ExternalCopy(true);
                Check(copied.Run()==PreviewClipboard.ChangedAfterPaste && copied.Pasted==1 &&
                    copied.Clears==1 && copied.Values[13].SequenceEqual(U("new")));
                var rolled=Packet(kind); var rollback=rolled.Snapshot();
                rolled.Reject=id=>rolled.Clears==1 && id==13;
                Check(rolled.Run()!=null && rolled.Pasted==0 && rolled.Same(rollback));
                var changed=Packet(kind); changed.OnRead=()=>changed.Sequence++;
                Check(changed.Run()!=null && changed.Clears==0 && changed.Pasted==0);
                var anonymous=Packet(kind); anonymous.Owner=0;
                Check(anonymous.Run()==PreviewClipboard.Unsupported && anonymous.Reads==0 && anonymous.Clears==0);
            }
        });
        test("微信多行链接：光标拍完会话后短暂闪灭，只在原会话中等一次，过期或剪贴板变化立即停止", () => {
            foreach(string scene in new[]{"beforeStage","afterStage","focus","cancel","newCopy","never","deadline"})
            {
                var f=new Fake();
                var original=f.Snapshot();
                bool blink=false;
                f.VisibleCaret=()=>!blink || scene is not ("never" or "deadline") && f.Time>=90;
                f.OnRead=()=>{if(f.Clears==0 && scene=="beforeStage")blink=true;};
                f.AfterClose=()=>{if(f.Clears==1 && scene!="beforeStage")blink=true;};
                f.OnWait=()=>{
                    if(f.Clears!=1 || f.Pasted!=0) return;
                    if(scene=="focus")f.InFocus=false;
                    if(scene=="cancel")f.Stop=true;
                    if(scene=="newCopy")f.ExternalCopy(true);
                    if(scene=="deadline") {f.Time=851; blink=false;}
                };
                var issue=f.Run("操作指南如下：\nhttps://example.invalid/guide");
                bool filled=scene is "beforeStage" or "afterStage";
                Check((issue==null)==filled && f.Pasted==(filled ? 1 : 0) && !f.Locked);
                if (filled) Check(f.Time==540);
                Check(scene=="newCopy" ? f.Clears==1 && f.Values[13].SequenceEqual(U("new")) :
                    f.Clears==2 && f.Same(original));
            }
            var opaque=PrivateText();
            var prior=opaque.Snapshot();
            var permit=opaque.Permit()!;
            var opens=opaque.Opens;
            opaque.VisibleCaret=()=>opaque.Opens==opens;
            Check(opaque.Run("操作指南如下：\nhttps://example.invalid/guide",permit)!=null &&
                opaque.Clears==0 && opaque.Pasted==0 && !permit.Discarded && opaque.Same(prior));
        });
        test("微信图文续写：剪贴板换好后可等待光标重现，始终保留会话及剪贴板检查", () => {
            foreach(bool loseFocus in new[] {false,true})
            {
                var f=new Fake(false);
                var snapshot=f.Snapshot();
                var result=PreviewClipboard.PasteMixedPart(Sample,null,f,()=>f.InFocus,
                    ()=>f.Clears==0 || f.Time>=90,()=>false,()=>f.Pasted++,
                    ms=> {Check(!f.Locked); f.Time+=ms; if(loseFocus) f.InFocus=false; return Task.CompletedTask;},
                    ()=>f.Time).GetAwaiter().GetResult();
                Check(f.Same(snapshot) && !f.Locked && f.Pasted==(loseFocus ? 0 : 1) && (result==null)==!loseFocus);
            }
        });
        test("微信整段草稿：未知、文件、GDI、无效编码及超限数据绝不覆盖", () => {
            foreach (uint format in new uint[] { 2, 8, 15, 0x200, 0xc111 })
            {
                var f = new Fake(); f.Values[format] = new byte[] { 1 };
                Check(f.Run() == PreviewClipboard.Unsupported && f.Clears == 0 && f.Reads == 0 && f.Pasted == 0);
            }
            foreach (var malformed in new[] { "x\ud823", "x\u0000", "x\u2028", "x\u001b", "x\ufffe" })
            {
                var f = new Fake();
                Check(f.Run(malformed) != null && f.Opens == 0 && f.Pasted == 0);
            }
            var large = new Fake(); large.Values[Html] = new byte[4 * 1024 * 1024 + 1];
            Check(large.Run() == PreviewClipboard.Unsupported && large.Clears == 0 && large.Pasted == 0);
            var unavailable = new Fake { Fault = true };
            Check(unavailable.Run() != null && unavailable.Clears == 0 && unavailable.Pasted == 0);
        });
        test("微信整段草稿：光标超时、取消、变焦、剪贴板变化及延迟渲染在写入前停止", () => {
            foreach (var reason in new[] { "caret", "lost", "stop", "owner", "zero", "change", "delay", "timeout", "busy" })
            {
                var f = new Fake();
                if (reason == "caret") f.VisibleCaret = () => false;
                if (reason == "zero") f.Sequence = 0;
                if (reason == "busy") f.BusyUntil = 1;
                f.BeforeOpen = () => { if (reason == "change") f.Sequence++; if (reason == "owner") f.Owner++; };
                f.OnRead = () => {
                    if (reason == "delay") f.Sequence++;
                    if (reason == "timeout") f.Time = 851;
                    if (reason == "lost") f.InFocus = false;
                    if (reason == "stop") f.Stop = true;
                };
                Check(f.Run() != null && f.Clears == 0 && f.Pasted == 0);
            }
        });
        test("微信整段草稿：临时写入失败、派发前焦点变化、取消或超时均撤回", () => {
            foreach (var reason in new[] { "partial", "focus", "stop", "caret", "timeout" })
            {
                var f = new Fake();
                var old = f.Snapshot();
                f.Reject = id => reason == "partial" && f.Clears == 1 && id == 13;
                f.AfterClose = () => {
                    if (reason == "focus") f.InFocus = false;
                    if (reason == "stop") f.Stop = true;
                    if (reason == "caret") f.VisibleCaret = () => false;
                    if (reason == "timeout") f.Time = 851;
                };
                Check(f.Run() != null && f.Pasted == 0 && f.Clears == 2 && f.Same(old));
            }
        });
        test("微信整段草稿：同一进程或其他窗口复制优先，恢复加锁后再次核对", () => {
            foreach (bool own in new[] { false, true })
            foreach (var at in new[] { "ready", "settling", "restore" })
            {
                var f = new Fake();
                f.BeforeOpen = () => { if (f.Opens == 3 && at == "restore") f.ExternalCopy(own); };
                f.AfterClose = () => { if (f.Opens == 2 && at == "ready") f.ExternalCopy(own); };
                f.OnWait = () => { if (at == "settling") f.ExternalCopy(own); };
                string? issue = f.Run();
                Check(issue != null && f.Pasted == (at == "ready" ? 0 : 1) && f.Clears == 1 &&
                    f.Values.Count == 1 && f.Values[13].SequenceEqual(U("new")));
                if (at != "ready") Check(WeChatQaClipboard.Unconfirmed(issue));
            }
        });
        test("微信整段草稿：校验暂存标记、完整字节和隐私标记，拒绝额外格式或重入", () => {
            foreach (var reason in new[] { "marker", "privacy", "payload", "extra", "reenter" })
            {
                var f = new Fake();
                var old = f.Snapshot();
                f.AfterClose = () => {
                    if (f.Opens != 1) return;
                    if (reason == "marker") f.Values[0xc000][0] ^= 1;
                    if (reason == "privacy") f.Values[0xc001][0] ^= 1;
                    if (reason == "payload") f.Values[13][0] ^= 1;
                    if (reason == "extra") f.Values[0xc01f] = new byte[4];
                    if (reason == "reenter")
                    {
                        var nested = new Fake();
                        var blocked = PreviewClipboard.Paste(Sample, nested, () => true, () => true, () => false,
                            () => throw new Exception("不得重入"), _ => Task.CompletedTask,
                            () => 0).GetAwaiter().GetResult();
                        Check(blocked != null && nested.Opens == 0);
                    }
                };
                var result = f.Run();
                if (reason == "reenter") Check(result == null && f.Pasted == 1 && f.Same(old));
                else Check(result == PreviewClipboard.RestoreIssue && f.Pasted == 0 && f.Clears == 1);
            }
        });
        test("微信纯图与图文：慢速检查后仍能填入，超时、切聊或剪贴板变化不重试", () => {
            foreach (bool image in new[]{true,false})
            foreach (string scenario in new[]{"stable","blink","expired","interrupted","changed","switched","moved","noCaret"})
            {
                var f=new Fake(false);
                var original=f.Snapshot();
                f.AfterClose=()=> {
                    if(f.Opens!=2) return;
                    f.Time=906; // Observed delay from preflight to publication.
                    if (scenario=="changed") f.ExternalCopy(false);
                    if (scenario=="interrupted") f.Stop=true;
                    if (scenario=="switched") f.InFocus=false;
                };
                bool Anchor()
                {
                    if(f.Clears==0) return true;
                    if(scenario=="expired") f.Time=1601;
                    if(scenario=="moved") f.InFocus=false;
                    return scenario!="noCaret" && (scenario!="blink" || f.Time>=1430);
                }
                var issue=PreviewClipboard.PasteMixedPart(image ? null : Sample,image ? new byte[]{1,2,3} : null,f,
                    ()=>f.InFocus,Anchor,()=>f.Stop,()=>{
                        Check(f.Time<=1600 && f.InFocus && !f.Stop && !f.Locked);
                        f.Pasted++;
                    },ms=>{ Check(!f.Locked); f.Time+=ms; return Task.CompletedTask; },()=>f.Time).GetAwaiter().GetResult();
                bool positive=scenario is "stable" or "blink";
                Check((issue==null)==positive && f.Pasted==(positive ? 1 : 0) && !f.Locked &&
                    (scenario=="changed" ? f.Clears==1 && f.Values[13].SequenceEqual(U("new")) :
                        f.Clears==2 && f.Same(original)));
            }
        });
        test("微信整段草稿：派发结果不明不重试，恢复占用和失败均有明确结果", () => {
            foreach (var reason in new[] { "partial", "focus", "transient", "busy", "broken" })
            {
                var f = new Fake();
                var old = f.Snapshot();
                f.OnPaste = () => {
                    if (reason == "partial") throw new InvalidOperationException();
                    if (reason == "focus") f.InFocus = false;
                    if (reason == "transient") f.BusyUntil = 4;
                    if (reason == "busy") f.BusyUntil = 100;
                    if (reason == "broken") f.Reject = id => id == Rtf;
                };
                string? issue = f.Run();
                Check(f.Pasted == 1 && f.Time >= 450);
                if (reason is "busy" or "broken")
                    Check(issue == PreviewClipboard.RestoreIssue && WeChatQaClipboard.Unconfirmed(issue) && f.Opens <= 14);
                else Check((reason == "transient" ? issue == null : issue == WeChatQaClipboard.UnknownInput) && f.Same(old));
            }
        });
    }
}
