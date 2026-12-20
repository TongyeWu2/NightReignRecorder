using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace NightReignRecorder.Core;

/// <summary>The official personal-token browser flow; never returns secrets in diagnostics.</summary>
public sealed class TencentBrowserAuth : IDisposable
{
    readonly HttpClient http;
    readonly string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    readonly DateTime expires = DateTime.UtcNow.AddMinutes(5);
    public string Url => "https://docs.qq.com/scenario/open-claw.html?nlc=1&authType=1&code=" + code + "&mcp_source=desktop";
    public TencentBrowserAuth(HttpMessageHandler? handler = null)
    {
        http = handler == null ? new(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) : new(handler);
        http.Timeout = TimeSpan.FromSeconds(20); http.MaxResponseContentBufferSize = 65536;
    }
    // Call only after the user clicks the local "I have authorized" button.
    public async Task<TencentCredentials> Finish(CancellationToken ct = default)
    {
        if (DateTime.UtcNow > expires) throw new InvalidOperationException("授权链接已过期，请重新打开授权页面。");
        try
        {
            using var response = await http.GetAsync("https://docs.qq.com/oauth/v2/mcp/token/get?code=" + code, ct);
            if (!response.IsSuccessStatusCode) throw new IOException("腾讯授权连接未完成，请稍后重试。");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)); var root = doc.RootElement;
            if (root.TryGetProperty("ret", out var ret) && ret.ValueKind == JsonValueKind.Number && ret.TryGetInt32(out int status) && status != 0)
                throw new IOException(status == 11510 ? "尚未完成浏览器授权，请登录并允许后再点击“我已完成授权”。" : $"腾讯授权失败（业务码 {status}），请重新授权或检查账号权益。");
            string token = root.TryGetProperty("data", out var data) ? TencentMcpClient.Text(data, "token") : "";
            if (token.Length is < 1 or > 8192 || token.Any(c => c < 33 || c > 126)) throw new InvalidDataException("腾讯未返回有效授权，请重新登录授权。");
            return new("", "", "", token);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException) { throw new IOException("腾讯授权响应未完成，请检查网络后重试。"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("腾讯授权请求超时，请重试。"); }
    }
    public void Dispose() => http.Dispose();
}
