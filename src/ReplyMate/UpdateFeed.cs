using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ReplyMate;

// Only product versions published by this project. Build metadata is not part of precedence.
internal readonly record struct HelperVersion(int Major, int Minor, int Patch, int? Preview) : IComparable<HelperVersion>
{
    internal static bool TryParse(string? value, out HelperVersion version)
    {
        version = default;
        if (value == null || value.Length > 64 || !Regex.IsMatch(value,
            @"\A(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:-preview\.(0|[1-9][0-9]{0,8}))?\z"))
            return false;
        var n = value.Replace("-preview.", ".", StringComparison.Ordinal).Split('.')
            .Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        version = new(n[0], n[1], n[2], n.Length == 4 ? n[3] : null);
        return true;
    }

    internal static HelperVersion Parse(string value) => TryParse(value, out var parsed) ? parsed :
        throw new InvalidDataException("无法识别当前版本，请使用完整的回复小精灵发行包。");

    public int CompareTo(HelperVersion other) =>
        (Major, Minor, Patch, Preview ?? int.MaxValue).CompareTo(
            (other.Major, other.Minor, other.Patch, other.Preview ?? int.MaxValue));
    public override string ToString() => FormattableString.Invariant($"{Major}.{Minor}.{Patch}") +
        (Preview.HasValue ? FormattableString.Invariant($"-preview.{Preview}") : "");
}

internal sealed record HelperRelease(HelperVersion Version, string Notes, long Size, string? Sha256)
{
    internal const string Repo = "muzi59418-creator/quick-helper";
    internal const int MaximumBytes = 192 * 1024 * 1024;
    internal string Package => $"quick-helper-{Version}-win-x64";
    internal string Url => $"https://github.com/{Repo}/releases/download/v{Version}/{Package}.zip";

    internal void RequireUpgrade(HelperVersion current)
    {
        if (current.CompareTo(Version) >= 0 || (current.Preview == null && Version.Preview != null))
            throw new InvalidDataException("版本不属于当前更新通道，或并不比本机新。");
        if (Sha256 is not { Length: 64 } || !Sha256.All(char.IsAsciiHexDigit) || Size is <= 0 or > MaximumBytes)
            throw new InvalidDataException("此版本缺少可验证的 Windows x64 完整包或 SHA-256 校验值，已停止更新。");
    }
}

internal sealed class UpdateFeed : IDisposable
{
    readonly HttpClient client;
    internal UpdateFeed(HttpMessageHandler? handler = null)
    {
        // No cookies, credentials, automatic redirects or local mirror overrides.
        client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("QuickHelper-UpdateCheck/1.0");
    }
    public void Dispose() => client.Dispose();

    internal async Task<HelperRelease?> CheckAsync(HelperVersion current, CancellationToken token)
    {
        HelperRelease? latest = null;
        for (int page = 1; page <= 5; page++)
        {
            using var json = new MemoryStream();
            await FetchAsync(new Uri($"https://api.github.com/repos/{HelperRelease.Repo}/releases?per_page=100&page={page}"),
                json, 8 * 1024 * 1024, null, token).ConfigureAwait(false);
            using var parsed = JsonDocument.Parse(json.ToArray());
            var list = parsed.RootElement;
            foreach (var item in list.EnumerateArray())
            {
                string? tag = item.GetProperty("tag_name").GetString();
                if (item.GetProperty("draft").GetBoolean() || tag is not { Length: > 1 } || tag[0] != 'v' ||
                    !HelperVersion.TryParse(tag[1..], out var version) ||
                    (version.Preview == null && item.GetProperty("prerelease").GetBoolean()) ||
                    (current.Preview == null && version.Preview != null) ||
                    (latest != null && version.CompareTo(latest.Version) <= 0)) continue;

                var notes = item.TryGetProperty("body", out var body) ? body.GetString()?.Trim() : null;
                if (notes?.Length > 4000) notes = notes[..4000] + "…";
                latest = new HelperRelease(version, notes ?? "", 0, null);
                var matches = item.GetProperty("assets").EnumerateArray()
                    .Where(a => a.GetProperty("name").GetString() == latest.Package + ".zip").ToList();
                if (matches.Count != 1) continue;
                var asset = matches[0];
                if (asset.GetProperty("state").GetString() != "uploaded" ||
                    asset.GetProperty("browser_download_url").GetString() != latest.Url ||
                    !asset.TryGetProperty("digest", out var digest) || digest.GetString() is not string value ||
                    !value.StartsWith("sha256:", StringComparison.Ordinal)) continue;
                latest = latest with { Size = asset.GetProperty("size").GetInt64(), Sha256 = value[7..] };
            }
            if (list.GetArrayLength() < 100) return latest;
        }
        throw new InvalidDataException("版本记录过多，无法确认最新版本，请稍后重试。");
    }

    internal Task DownloadAsync(HelperVersion current, HelperRelease release, Stream destination, CancellationToken token)
    {
        release.RequireUpgrade(current);
        return FetchAsync(new Uri(release.Url), destination, release.Size, release.Size, token);
    }

    // Feed never redirects. Asset requests start at the fixed, canonical release URL above.
    // Only GitHub's HTTPS release CDN can receive a redirect, never a browser or shell.
    internal static bool IsCdn(Uri target) => target.IsAbsoluteUri && target.Scheme == Uri.UriSchemeHttps &&
        target.IsDefaultPort && target.UserInfo.Length == 0 && target.Fragment.Length == 0 &&
        target.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    async Task FetchAsync(Uri url, Stream output, long limit, long? exact, CancellationToken token)
    {
        for (var redirects = 0; ; ++redirects)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (exact != null && redirects < 2 && response.StatusCode is HttpStatusCode.Redirect or
                HttpStatusCode.MovedPermanently or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (response.Headers.Location is not Uri next || !IsCdn(next))
                    throw new InvalidDataException("更新包下载地址不可信，已停止更新。");
                url = next;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("GitHub 暂时不可用。");
            if (response.Content.Headers.ContentLength is long length && (length > limit || exact != null && length != exact))
                throw new InvalidDataException("下载大小与发布记录不一致，已停止更新。");
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > limit) throw new InvalidDataException("下载内容超过安全大小，已停止更新。");
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
            if (exact != null && total != exact) throw new InvalidDataException("更新包下载不完整，请重新检查更新。");
            return;
        }
    }
}
