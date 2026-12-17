using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace ReplyMate;

// The portable library may be backed up, shared or restored on another PC.
// Consent to lose a clipboard must never travel with that library.
internal static class DraftClipboardConsent
{
    const string Key = @"Software\ReplyMate\DraftClipboard";
    internal static bool ConfirmChange(bool previous,bool requested,Func<bool> confirm)
        => previous || !requested || confirm();

    internal static string ValueName(string directory,bool allowSameWeChatSession=false,bool explicitArrow=false,bool arrowReplacement=false) =>
        (arrowReplacement ? "ReplaceOpaqueWeChatArrowV1_" : explicitArrow ? "ReplaceObservedWeChatArrowCopyV1_" : allowSameWeChatSession ? "ReplaceObservedWeChatMenuCopyV1_" : "ReplaceKnownTextV2_")+
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant())));

    internal static bool Enabled() => Token()!=null;
    internal static bool WeChatCopyEnabled() => WeChatCopyToken()!=null;

    internal static Guid? Token() => ReadToken(false);
    internal static Guid? WeChatCopyToken() => ReadToken(true);
    internal static Guid? WeChatArrowCopyToken() => ReadToken(true,explicitArrow:true);

    internal static Guid? PersonalReplacementToken() => ReadToken(false,arrowReplacement:true);

    static Guid? ReadToken(bool allowSameWeChatSession,bool explicitArrow=false,bool arrowReplacement=false)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            var value=key?.GetValue(ValueName(AppContext.BaseDirectory,allowSameWeChatSession,explicitArrow,arrowReplacement),null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value is string s && Guid.TryParseExact(s,"N",out var token) && token!=Guid.Empty ? token : null;
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        { return null; }
    }

    internal static void Save(bool enabled,bool allowSameWeChatSession=false,bool explicitArrow=false,bool arrowReplacement=false)
    {
        var name = ValueName(AppContext.BaseDirectory,allowSameWeChatSession,explicitArrow,arrowReplacement);
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        var token=enabled ? (Guid?)Guid.NewGuid() : null;
        if (token is Guid value) key.SetValue(name,value.ToString("N"),RegistryValueKind.String);
        else key.DeleteValue(name,false);
        if (ReadToken(allowSameWeChatSession,explicitArrow,arrowReplacement)!=token) throw new IOException("未能保存剪贴板选项，请检查常用设置。");
    }
}

// A double-click can spend time revalidating focus or decoding images.
// Authorize only the clipboard present at that gesture, only on its first part.
internal sealed class DraftClipboardPermit
{
    readonly nint window, owner;
    readonly uint sequence;
    readonly Guid token;
    readonly Func<Guid?> currentToken;
    readonly int weChatPid;
    readonly uint[]? sourceFormats;
    readonly DraftClipboardPermit? generic;
    internal bool PersonalReplacement { get; private init; }
    internal bool OwnerlessReplacement => PersonalReplacement && owner==0;
    internal bool Discarded { get; private set; }
    internal bool ScopedWeChat => weChatPid>0;

    DraftClipboardPermit(nint window,nint owner,uint sequence,Guid token,Func<Guid?> currentToken,
        int weChatPid=0,DraftClipboardPermit? generic=null,uint[]? sourceFormats=null)
    {
        this.window=window; this.owner=owner; this.sequence=sequence; this.token=token; this.currentToken=currentToken;
        this.weChatPid=weChatPid; this.generic=generic; this.sourceFormats=sourceFormats;
    }

    internal static DraftClipboardPermit? Capture(IDraftClipboard bus,Func<Guid?> currentToken)
    {
        var before=bus.Sequence;
        var source=bus.Owner;
        if (bus.Window==0 || before==0 || source==0 || currentToken() is not Guid token || token==Guid.Empty ||
            bus.Sequence!=before || bus.Owner!=source) return null;
        return new(bus.Window,source,before,token,currentToken);
    }

    // Independently confirmed, Windows-user + installation scoped. Never
    // fall back to the double-click or observed menu-copy capability.
    internal static DraftClipboardPermit? CapturePersonalReplacement(IDraftClipboard bus,bool personalWeChat,
        bool isolatedQa,Func<Guid?> currentToken)
    {
        if (!personalWeChat || isolatedQa) return null;
        var before=bus.Sequence;
        var source=bus.Owner;
        if (bus.Window==0 || before==0 || currentToken() is not Guid token || token==Guid.Empty ||
            bus.Sequence!=before || bus.Owner!=source)
        { DraftTrace.Mark(DraftEvent.ClipboardPersonalPermitMissing); return null; }
        uint[]? formats=null;
        if(source==0)
        {
            // A destroyed clipboard-owner window can leave a valid packet
            // with a nonzero sequence. Pin bounded metadata under the lock;
            // never request or inspect its contents to get permission.
            if(!bus.Open()) return null;
            bool closed;
            try
            {
                if (bus.Sequence!=before || bus.Owner!=0 || bus.Formats(IDraftClipboard.PersonalFormatLimit) is not {} available ||
                    !BoundedFormats(available)) return null;
                formats=available.ToArray();
            }
            finally { closed=bus.Close(); }
            if(!closed || currentToken()!=token || bus.Sequence!=before || bus.Owner!=0) return null;
        }
        DraftTrace.Mark(DraftEvent.ClipboardPersonalPermitCaptured);
        return new(bus.Window,source,before,token,currentToken,sourceFormats:formats)
            { PersonalReplacement=true };
    }

    internal static DraftClipboardPermit? CaptureForWeChat(IDraftClipboard bus,int verifiedPid,
        Func<Guid?> copyToken,Func<Guid?> plainToken)
    {
        var ordinary=Capture(bus,plainToken);
        if (verifiedPid<=0 || copyToken() is not Guid enabled || enabled==Guid.Empty)
        { DraftTrace.Mark(DraftEvent.ClipboardScopedDisabled); return ordinary; }
        var before=bus.Sequence;
        var source=bus.Owner;
        if (bus.Window==0 || before==0 || source==0 || bus.ProcessOf(source)!=verifiedPid ||
            bus.Sequence!=before || bus.Owner!=source)
        {
            DraftTrace.Mark(DraftEvent.ClipboardScopedOwnerUnverified);
            return ordinary;
        }
        if (!bus.Open()) { DraftTrace.Mark(DraftEvent.ClipboardScopedOpenUnavailable); return ordinary; }
        bool closed;
        uint[]? formats;
        try
        {
            formats=bus.Formats();
            if (formats==null || !IsObservedMenuCopy(bus,formats) ||
                bus.Sequence!=before || bus.Owner!=source || bus.ProcessOf(source)!=verifiedPid)
            {
                DraftTrace.Mark(DraftEvent.ClipboardScopedShapeUnverified);
                return ordinary;
            }
        }
        finally { closed=bus.Close(); }
        if (!closed || copyToken()!=enabled || bus.Sequence!=before || bus.Owner!=source) return ordinary;
        DraftTrace.Mark(DraftEvent.ClipboardScopedCaptured);
        return new(bus.Window,source,before,enabled,copyToken,verifiedPid,ordinary,formats);
    }

    bool ScopedCurrent(IDraftClipboard bus) => !Discarded && bus.Window==window &&
        bus.Owner==owner && bus.Sequence==sequence && bus.ProcessOf(owner)==weChatPid && currentToken()==token;

    internal bool Current(IDraftClipboard bus) => !Discarded && bus.Window==window &&
        bus.Owner==owner && bus.Sequence==sequence &&
        (currentToken()==token && (weChatPid==0 || bus.ProcessOf(owner)==weChatPid) ||
         generic?.Current(bus)==true);

    static bool IsPlainTextAlias(string? name) =>
        string.Equals(name,"text/plain",StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name,"text/plain;charset=utf-8",StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name,"text/plain;charset=utf-16",StringComparison.OrdinalIgnoreCase);

    // A registered ID gives no data-type guarantee. The lower-level text
    // opt-in uses only known plain-text aliases. Independently approved
    // personal replacement may lose opaque content, but pins just its
    // bounded format metadata; it never reads an unknown provider.
    static bool BoundedFormats(uint[] formats)=>formats.Length is >0 and <=IDraftClipboard.PersonalFormatLimit &&
        formats.All(f=>f!=0) && formats.Distinct().Count()==formats.Length;

    internal bool Allows(IDraftClipboard bus,uint[] formats)
    {
        if (!Current(bus)) return false;
        if (PersonalReplacement)
            return BoundedFormats(formats) && (!OwnerlessReplacement ||
                sourceFormats!=null && sourceFormats.SequenceEqual(formats)) && Current(bus);
        if (weChatPid==0)
            return formats.Contains(13u) && formats.Any(f=>f>=0xc000) &&
                formats.All(f=>f is 1 or 7 or 13 or 16 ||
                    f is >=0xc000 and <=0xffff && IsPlainTextAlias(bus.RegisteredName(f))) && Current(bus);
        if (generic?.Allows(bus,formats)==true) return Current(bus);
        // These two OLE names do NOT establish that the underlying data is
        // only text. The separate same-WeChat-process choice explicitly
        // permits losing this precise observed menu-copy packet, without
        // inspecting old data or opening a general unknown-format exception.
        if (sourceFormats!=null && formats.SequenceEqual(sourceFormats) &&
            IsObservedMenuCopy(bus,formats) && ScopedCurrent(bus)) return true;
        DraftTrace.Mark(DraftEvent.ClipboardScopedShapeUnverified);
        return false;
    }

    static bool IsObservedMenuCopy(IDraftClipboard bus,uint[] formats)
    {
        if(formats.Length!=6 || formats.Distinct().Count()!=6 ||
            !formats.Contains(1u) || !formats.Contains(7u) || !formats.Contains(13u) || !formats.Contains(16u)) return false;
        var names=formats.Where(f=>f is >=0xc000 and <=0xffff).Select(bus.RegisteredName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.Count==2 && names.Contains("DataObject") && names.Contains("Ole Private Data");
    }

    internal void MarkDiscarded() => Discarded=true;

    internal static string Notice(string status,string? issue,DraftClipboardPermit? permit)
    {
        if (permit?.Discarded==true) return "兼容模式已丢弃旧剪贴板。"+status;
        if (issue==PreviewClipboard.Unsupported)
            return status+(permit?.PersonalReplacement==true ?
                "\n本次未能安全接管剪贴板，旧内容未替换，可以直接重试。" :
                "\n原剪贴板已保留。如需直接使用，请在常用设置确认「允许个人微信话术填入和发送时替换无法备份的剪贴板内容」。只对本 Windows 用户和此安装生效。");
        return status;
    }
}
