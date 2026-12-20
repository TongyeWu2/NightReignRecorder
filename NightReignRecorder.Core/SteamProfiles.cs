using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace NightReignRecorder.Core;

public static class SteamIds
{
    public const ulong Base = 76561197960265728;
    public static bool Valid(string value) => value.Length == 17 && ulong.TryParse(value, out var id) && id > Base && id <= Base + uint.MaxValue;
    public static string FromAccount(uint id) => (Base + id).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static string Url(string id) => "https://steamcommunity.com/profiles/" + id;
    public static string? Direct(string input)
    {
        input = input.Trim();
        if (Valid(input)) return input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Host != "steamcommunity.com" || uri.Scheme != "https" && uri.Scheme != "http") return null;
        var m = Regex.Match(uri.AbsolutePath, @"^/profiles/(\d{17})/?$");
        return m.Success && Valid(m.Groups[1].Value) ? m.Groups[1].Value : null;
    }
}

public sealed record Player(string SteamId, string Name)
{
    public string Url => SteamIds.Url(SteamId);
}
public sealed record ProfileCache(string Name, DateTime UpdatedUtc);
public sealed class SteamProfiles : IDisposable
{
    readonly HttpClient http;
    readonly string cachePath;
    readonly Dictionary<string, ProfileCache> cache;
    readonly SemaphoreSlim gate = new(1);
    public SteamProfiles(string cachePath)
    {
        this.cachePath = cachePath;
        cache = JsonStore.Read(cachePath, () => new Dictionary<string, ProfileCache>());
        http = new(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NightReignRecorder/1.0");
    }
    async Task<XDocument> GetXml(Uri uri, CancellationToken ct)
    {
        for (int i = 0; i < 4; i++)
        {
            if (uri.Scheme != "https" || uri.Host != "steamcommunity.com") throw new InvalidDataException("Steam 主页跳转到非 Steam 地址，已停止。");
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            { uri = new Uri(uri, location); continue; }
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 });
            return XDocument.Load(reader);
        }
        throw new IOException("Steam 主页重定向次数过多。");
    }
    public async Task<Player> Resolve(string input, CancellationToken ct = default)
    {
        var id = SteamIds.Direct(input);
        Uri uri;
        if (id != null) uri = new(SteamIds.Url(id) + "?xml=1");
        else
        {
            if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var u) || u.Host != "steamcommunity.com"
                || u.Scheme is not ("https" or "http") || !Regex.IsMatch(u.AbsolutePath, @"^/id/[^/]+/?$"))
                throw new ArgumentException("请输入 SteamID64、/profiles/ 主页链接或 /id/ 自定义 Steam 主页链接。");
            uri = new Uri("https://steamcommunity.com" + u.AbsolutePath.TrimEnd('/') + "?xml=1");
        }
        await gate.WaitAsync(ct);
        try
        {
            if (id != null && cache.TryGetValue(id, out var fresh) && DateTime.UtcNow - fresh.UpdatedUtc < TimeSpan.FromMinutes(15)) return new(id, fresh.Name);
            try
            {
                var xml = await GetXml(uri, ct);
                var resolved = xml.Root?.Element("steamID64")?.Value.Trim() ?? "";
                var name = xml.Root?.Element("steamID")?.Value ?? "";
                if (!SteamIds.Valid(resolved) || string.IsNullOrWhiteSpace(name) || id != null && id != resolved) throw new InvalidDataException("Steam 未返回有效昵称和 SteamID64。");
                XmlConvert.VerifyXmlChars(name);
                cache[resolved] = new(name, DateTime.UtcNow); JsonStore.Write(cachePath, cache);
                return new(resolved, name);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or XmlException or InvalidDataException)
            {
                // A same-day cache is useful during a short Steam Community outage; UI labels it.
                if (!ct.IsCancellationRequested && id != null && cache.TryGetValue(id, out var old) && DateTime.UtcNow - old.UpdatedUtc < TimeSpan.FromDays(1)) return new(id, old.Name);
                throw new IOException("无法获取 Steam 昵称，请检查 Steam 社区连接后重试。", ex);
            }
        }
        finally { gate.Release(); }
    }
    public string? CachedName(string id) => cache.TryGetValue(id, out var c) ? c.Name : null;
    public void Dispose() { http.Dispose(); gate.Dispose(); }
}
