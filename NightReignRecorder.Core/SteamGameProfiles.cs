
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace NightReignRecorder.Core;

public enum SteamProfileVisibility { Unknown, Public, Private }
public enum SteamCommentsStatus { Unknown, Open, Closed }
public enum SteamHoursStatus { Unknown, Available, Private, NotListed, Unavailable }
public sealed record SteamGameProfile(string SteamId, string Name, double? Hours, SteamHoursStatus HoursStatus,
    SteamProfileVisibility Visibility, SteamCommentsStatus Comments, int? JesterCount, int? FunnyCount, DateTime ReadUtc, string Note = "")
{
    public string HoursLabel => HoursStatus == SteamHoursStatus.Private || Visibility == SteamProfileVisibility.Private ? "私密资料"
        : Hours.HasValue ? Hours.Value.ToString("N1", CultureInfo.CurrentCulture) + " h"
        : HoursStatus == SteamHoursStatus.Unavailable ? "读取失败" : "暂未获取";
    public string[] AccessLabels => [.. Visibility == SteamProfileVisibility.Private ? new[] { "私密资料" } : [],
        .. Comments == SteamCommentsStatus.Closed ? new[] { "关闭评论区" } : []];
    public string[] AwardLabels => [.. JesterCount is > 0 ? new[] { $"小丑 ×{JesterCount}" } : [],
        .. FunnyCount is > 0 ? new[] { $"欢乐有趣 ×{FunnyCount}" } : []];
}

/// <summary>Reads public Steam HTML only. No cookies, credentials, undocumented client access or game handles.</summary>
public sealed class SteamGameProfiles : IDisposable
{
    const int Limit = 2_000_000;
    readonly HttpClient http;
    readonly SemaphoreSlim gate = new(2);
    readonly ConcurrentDictionary<string, (SteamGameProfile Profile, DateTime Expires)> cache = new();
    static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);

    public SteamGameProfiles(HttpMessageHandler? handler = null)
    {
        http = handler == null ? new(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) : new(handler);
        http.Timeout = TimeSpan.FromSeconds(10);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NightReignRecorder/2.6 (public-profile-reader)");
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.8");
    }
    async Task<string> Get(string path, CancellationToken ct)
    {
        var uri = new Uri("https://steamcommunity.com" + path);
        for (int redirects = 0; redirects < 4; redirects++)
        {
            if (uri.Scheme != "https" || uri.IdnHost != "steamcommunity.com" || uri.Port != 443 || uri.UserInfo.Length != 0)
                throw new InvalidDataException("Steam 主页跳转到非 Steam 地址。");
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            { uri = new Uri(uri, location); continue; }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > Limit) throw new InvalidDataException("Steam 主页过大。");
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var bytes = new MemoryStream(); byte[] buffer = new byte[16384]; int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (bytes.Length + read > Limit) throw new InvalidDataException("Steam 主页超过读取上限。");
                bytes.Write(buffer, 0, read);
            }
            return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
        }
        throw new IOException("Steam 主页重定向次数过多。");
    }
    public async Task<SteamGameProfile> Read(string id, CancellationToken ct = default, bool force = false)
    {
        if (!SteamIds.Valid(id)) throw new ArgumentException("SteamID64 无效。");
        if (!force && cache.TryGetValue(id, out var prior) && prior.Expires > DateTime.UtcNow) return prior.Profile;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!force && cache.TryGetValue(id, out prior) && prior.Expires > DateTime.UtcNow) return prior.Profile;
            SteamGameProfile result; bool complete = true;
            try
            {
                result = ParseProfile(id, await Get("/profiles/" + id + "/?l=english", ct).ConfigureAwait(false));
                if (result.Visibility == SteamProfileVisibility.Public)
                {
                    try
                    {
                        var awards = ParseAwards(id, await Get("/profiles/" + id + "/awards/?l=schinese", ct).ConfigureAwait(false));
                        result = result with { JesterCount = awards.Jester, FunnyCount = awards.Funny };
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException)
                    { if (ct.IsCancellationRequested) throw; complete = false; result = result with { Note = "时长已获取，获奖数量暂未获取" }; }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException or JsonException)
            {
                if (ct.IsCancellationRequested) throw;
                result = new(id, "", null, SteamHoursStatus.Unavailable, SteamProfileVisibility.Unknown, SteamCommentsStatus.Unknown, null, null, DateTime.UtcNow, "Steam 资料暂不可读");
                complete = false;
            }
            cache[id] = (result, DateTime.UtcNow.Add(complete ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(1)));
            return result;
        }
        finally { gate.Release(); }
    }
    static HtmlDocument Document(string html)
    {
        if (html.Length > Limit) throw new InvalidDataException("Steam 页面过大。");
        var doc = new HtmlDocument { OptionMaxNestedChildNodes = 150 };
        doc.LoadHtml(html); return doc;
    }
    static string HasClass(string value) => "contains(concat(' ',normalize-space(@class),' '),' " + value + " ')";
    static HtmlNode? Class(HtmlNode root, string name) => root.SelectSingleNode(".//*[" + HasClass(name) + "]");
    static string Text(HtmlNode? node) => Regex.Replace(HtmlEntity.DeEntitize(node?.InnerText ?? ""), @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim();
    public static SteamGameProfile ParseProfile(string id, string html)
    {
        var doc = Document(html); var root = doc.DocumentNode;
        var match = Regex.Match(html, @"g_rgProfileData\s*=\s*(\{[^\r\n]+?\})\s*;", RegexOptions.CultureInvariant, RegexTimeout);
        string identity = "", name = "";
        if (match.Success)
        {
            using var profile = JsonDocument.Parse(match.Groups[1].Value, new JsonDocumentOptions { MaxDepth = 16 });
            if (profile.RootElement.TryGetProperty("steamid", out var value)) identity = value.GetString() ?? "";
            if (profile.RootElement.TryGetProperty("personaname", out value)) name = value.GetString() ?? "";
        }
        if (identity.Length == 0)
        {
            var canonical = root.SelectSingleNode("//link[@rel='canonical']")?.GetAttributeValue("href", "");
            var og = root.SelectSingleNode("//meta[@property='og:url']")?.GetAttributeValue("content", "");
            identity = SteamIds.Direct(canonical ?? "") ?? SteamIds.Direct(og ?? "") ?? "";
        }
        if (identity != id) throw new InvalidDataException("Steam 主页未返回匹配的账号，未使用页面内容。");
        name = Text(Class(root, "actual_persona_name")) is { Length: > 0 } actual ? actual : name;
        var privateNode = Class(root, "profile_private_info");
        if (privateNode != null && Regex.IsMatch(Text(privateNode), @"(?:profile is private|profile is friends only|个人资料.*(?:私密|好友)|资料.*不公开)", RegexOptions.IgnoreCase, RegexTimeout))
            return new(id, name, null, SteamHoursStatus.Private, SteamProfileVisibility.Private, SteamCommentsStatus.Unknown, null, null, DateTime.UtcNow);
        bool knownPublic = Class(root, "profile_content") != null && Class(root, "actual_persona_name") != null;
        if (!knownPublic) throw new InvalidDataException("Steam 资料页面结构暂不可识别。");
        SteamCommentsStatus comments = SteamCommentsStatus.Unknown;
        var commentArea = Class(root, "profile_comment_area");
        bool thread = root.SelectSingleNode("//*[@id='commentthread_Profile_" + id + "_area']") != null
            && html.Contains("InitializeCommentThread", StringComparison.Ordinal);
        if (thread) comments = SteamCommentsStatus.Open;
        else if (Class(root, "commentthread_disabled") != null
            || commentArea != null && Regex.IsMatch(Text(commentArea), @"(?:comments.*disabled|commenting.*disabled|评论.*关闭|不允许.*留言)", RegexOptions.IgnoreCase, RegexTimeout))
            comments = SteamCommentsStatus.Closed;
        // A verified legacy public-profile template omits the comment area when its owner disables comments.
        else if ((commentArea == null || Text(commentArea).Length == 0 && !commentArea.ChildNodes.Any(n => n.NodeType == HtmlNodeType.Element))
            && Class(root, "profile_rightcol") != null && Class(root, "profile_leftcol") != null
            && html.Contains("profile.js", StringComparison.Ordinal) && html.Contains("responsive_page_legacy_content", StringComparison.Ordinal))
            comments = SteamCommentsStatus.Closed;
        var games = root.SelectNodes("//*[" + HasClass("recent_game") + "]")?.ToArray() ?? [];
        HtmlNode? game = games.FirstOrDefault(node => (node.SelectNodes(".//a[@href]")?.ToArray() ?? []).Any(a =>
        {
            if (!Uri.TryCreate(a.GetAttributeValue("href", ""), UriKind.Absolute, out var u)) return false;
            return u.IdnHost is "store.steampowered.com" or "steamcommunity.com"
                && Regex.IsMatch(u.AbsolutePath, @"^/(?:app|games)/2622380(?:/|$)", RegexOptions.CultureInvariant, RegexTimeout);
        }));
        double? hours = null; SteamHoursStatus status = SteamHoursStatus.NotListed;
        if (game != null)
        {
            string details = Text(Class(game, "game_info_details"));
            var amount = Regex.Match(details, @"(?<hours>\d[\d,.\u00a0 ]*)\s+hrs?\s+on\s+record\b", RegexOptions.IgnoreCase, RegexTimeout);
            if (amount.Success && double.TryParse(amount.Groups["hours"].Value.Replace("\u00a0", "").Replace(" ", ""),
                NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double h) && h is >= 0 and <= 999999)
            { hours = h; status = SteamHoursStatus.Available; }
            else if (Regex.IsMatch(details, @"(?:Currently In-Game|last played on)", RegexOptions.IgnoreCase, RegexTimeout))
                status = SteamHoursStatus.Private;
            else status = SteamHoursStatus.Unknown;
        }
        return new(id, name, hours, status, SteamProfileVisibility.Public, comments, null, null, DateTime.UtcNow);
    }
    public static (int? Jester, int? Funny) ParseAwards(string id, string html)
    {
        var root = Document(html).DocumentNode;
        var header = Class(root, "profile_small_header_text") ?? throw new InvalidDataException("Steam 获奖页面结构未知。");
        var identities = header.SelectNodes(".//a[@href]")?.Select(a => SteamIds.Direct(a.GetAttributeValue("href", "").TrimEnd('/'))).OfType<string>().Distinct().ToArray() ?? [];
        if (identities.Length > 0 && (identities.Length != 1 || identities[0] != id)) throw new InvalidDataException("Steam 获奖账号不一致。");
        var headings = root.SelectNodes("//*[" + HasClass("profile_awards_header_title") + "]")?.ToArray() ?? [];
        var received = headings.FirstOrDefault(h => Text(h).Contains("获得的奖励", StringComparison.Ordinal) || Text(h).Contains("Awards Received", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Steam 未显示收到的奖励分区。");
        var section = received.SelectSingleNode("following-sibling::*[" + HasClass("profile_awards_section") + "][1]")
            ?? throw new InvalidDataException("Steam 收到奖励区域缺失。");
        int? Read(int reaction, string chinese, string english)
        {
            var values = new List<int>();
            foreach (var award in section.SelectNodes(".//*[" + HasClass("profile_award") + "]")?.ToArray() ?? [])
            {
                var img = Class(award, "profile_award_icon"); if (img == null) continue;
                string src = img.GetAttributeValue("src", ""), alt = img.GetAttributeValue("alt", "");
                if (!Regex.IsMatch(src, @"/loyalty/reactions/still/" + reaction + @"\.png(?:\?|$)", RegexOptions.CultureInvariant, RegexTimeout)
                    || alt != chinese && !alt.Equals(english, StringComparison.OrdinalIgnoreCase)) continue;
                var count = Regex.Match(Text(Class(award, "profile_award_name")), @"\(x([\d, ]+)\)", RegexOptions.CultureInvariant, RegexTimeout);
                if (!count.Success || !int.TryParse(count.Groups[1].Value.Replace(",", "").Replace(" ", ""), out int n) || n < 0 || n > 100_000_000) return null;
                values.Add(n);
            }
            return values.Count == 0 ? 0 : values.Count == 1 ? values[0] : null;
        }
        return (Read(19, "小丑", "Jester"), Read(28, "欢乐有趣", "Funny"));
    }
    public void Dispose() { http.Dispose(); gate.Dispose(); }
}
