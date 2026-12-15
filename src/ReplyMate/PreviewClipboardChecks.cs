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

    sealed class Fake : IDraftClipboard
    {
        public nint Window => 7;
        public nint Owner { get; set; } = 11;
        public uint Sequence { get; set; } = 10;
        public uint Register(string name) => (uint)(0xc000 + Array.IndexOf(Names,name));
        public readonly Dictionary<uint,byte[]> Values = new();
        internal int Clears, Pasted, Opens, Reads;
        internal long Time;
        internal bool Locked, Fault, Stop, InFocus = true;
        internal Func<bool> VisibleCaret = () => true;
        internal Action? BeforeOpen, OnRead, AfterClose, OnWait, OnPaste;
        internal Func<uint,bool>? Reject;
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
        public uint[] Formats() { Check(Locked); return Values.Keys.ToArray(); }
        public byte[]? Read(uint id, int limit)
        {
            Check(Locked);
            Reads++;
            OnRead?.Invoke();
            return !Fault && Values.TryGetValue(id, out var data) && data.Length <= limit ? data.ToArray() : null;
        }
        public bool Empty() { Check(Locked); Values.Clear(); ++Clears; ++Sequence; Owner = Window; return true; }
        [DllImport("kernel32.dll")] static extern nint GlobalFree(nint h);
        public bool Put(uint id, nint block)
        {
            Check(Locked && block != 0);
            if (Reject?.Invoke(id) == true) return false;
            Values.Add(id, DraftBlock.Copy(block, (id is 8 or 17 ? 32 : 4) * 1024 * 1024)!);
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
        internal string? Run(string sample = Sample)
        {
            string? issue = PreviewClipboard.Paste(sample, this, () => InFocus, () => VisibleCaret(), () => Stop,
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
                () => Time).GetAwaiter().GetResult();
            Check(!Locked && !PreviewClipboard.Active(Window));
            return issue;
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

    internal static void Run(Action<string,Action> test)
    {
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
