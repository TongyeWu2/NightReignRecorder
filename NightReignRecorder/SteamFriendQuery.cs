using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using NightReignRecorder.Core;

namespace NightReignRecorder;

/// <summary>
/// Keeps the Steam SDK in a short-lived child so the resident recorder never
/// registers itself as the game. The protocol uses redirected stdout only.
/// </summary>
internal static class SteamFriendQuery
{
    private const string HelperOption = "--friend-query";
    private const int ProtocolVersion = 1;
    private const int MaxPeers = 16;
    private static readonly object Sync = new();
    private static string cacheKey = "";
    private static Dictionary<string, bool?> cachedResults = new(StringComparer.Ordinal);
    private static DateTime cacheExpiresUtc;
    private static string lastStatus = "好友状态尚未读取";
    public static string LastStatus => Volatile.Read(ref lastStatus);

    public static IReadOnlyDictionary<string, bool?> Read(string toolPath, string expectedSelfId, string[] peerIds)
    {
        string[] ids = peerIds.Where(SteamIds.Valid).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var unknown = ids.ToDictionary(id => id, _ => (bool?)null, StringComparer.Ordinal);
        if (ids.Length == 0) return unknown;
        lock (Sync)
        {
            string? requestKey = null;
            try
            {
                if (ids.Length > MaxPeers || !SteamIds.Valid(expectedSelfId))
                    return Unavailable(unknown, "请先确认本人 SteamID64 和当前队友");
                if (string.IsNullOrWhiteSpace(toolPath))
                    return Unavailable(unknown, "未设置 SteamP2PInfo 路径");
                string fullToolPath = Path.GetFullPath(toolPath);
                if (!File.Exists(fullToolPath) || !File.Exists(Path.Combine(Path.GetDirectoryName(fullToolPath)!, "steam_api64.dll")))
                    return Unavailable(unknown, "SteamP2PInfo 的 Steam SDK 文件缺失");

                string key = fullToolPath.ToUpperInvariant() + "\n" + expectedSelfId + "\n" + string.Join(',', ids);
                requestKey = key;
                if (key == cacheKey && DateTime.UtcNow < cacheExpiresUtc)
                    return new Dictionary<string, bool?>(cachedResults, StringComparer.Ordinal);

                string nonce = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
                string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path");
                var start = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                    StandardErrorEncoding = new UTF8Encoding(false),
                    WorkingDirectory = AppContext.BaseDirectory
                };
                // Also supports an unpackaged development build hosted by dotnet.
                if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    string assembly = Assembly.GetExecutingAssembly().Location;
                    if (string.IsNullOrEmpty(assembly)) throw new InvalidOperationException("Missing managed entry point");
                    start.ArgumentList.Add(assembly);
                }
                start.ArgumentList.Add(HelperOption);
                start.ArgumentList.Add(nonce);
                start.ArgumentList.Add(fullToolPath);
                start.ArgumentList.Add(expectedSelfId);
                start.ArgumentList.Add(string.Join(',', ids));

                using var child = new Process { StartInfo = start };
                if (!child.Start()) return Cache(key, unknown, "Steam 好友查询未启动");
                using var outputTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
                Task<string> output = DrainTail(child.StandardOutput, outputTimeout.Token, keepOutput: true);
                Task<string> errors = DrainTail(child.StandardError, outputTimeout.Token, keepOutput: false);
                if (!child.WaitForExit(8000))
                {
                    // This Process object is the exact helper we just created. Never
                    // enumerate or terminate Steam, the game, or another recorder.
                    try { child.Kill(entireProcessTree: false); } catch (InvalidOperationException) { }
                    outputTimeout.Cancel();
                    return Cache(key, unknown, "Steam 好友查询超时，好友状态未知");
                }
                if (!Task.WhenAll(output, errors).Wait(500))
                {
                    outputTimeout.Cancel();
                    return Cache(key, unknown, "Steam 好友查询未返回完整结果");
                }
                if (child.ExitCode != 0) return Cache(key, unknown, "Steam 好友查询未完成，好友状态未知");
                // Native SDK diagnostics can precede our response; the final nonempty
                // line is the only protocol message, authenticated by this request nonce.
                string? line = output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                if (string.IsNullOrEmpty(line)) return Cache(key, unknown, "Steam 好友查询未返回结果");
                var response = JsonSerializer.Deserialize<Response>(line);
                if (response == null || response.Version != ProtocolVersion || response.RequestId != nonce
                    || response.Results == null || response.Results.Count != ids.Length
                    || ids.Any(id => !response.Results.ContainsKey(id)) || string.IsNullOrWhiteSpace(response.Status)
                    || response.Status.Length > 256)
                    return Cache(key, unknown, "Steam 好友查询结果无效");
                return Cache(key, response.Results, response.Status);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException
                or AggregateException or NotSupportedException)
            {
                return requestKey == null ? Unavailable(unknown, "Steam 好友查询失败，好友状态未知")
                    : Cache(requestKey, unknown, "Steam 好友查询失败，好友状态未知");
            }
        }
    }

    private static IReadOnlyDictionary<string, bool?> Unavailable(Dictionary<string, bool?> result, string status)
    {
        Volatile.Write(ref lastStatus, status);
        return result;
    }

    private static IReadOnlyDictionary<string, bool?> Cache(string key, IReadOnlyDictionary<string, bool?> result, string status)
    {
        cacheKey = key;
        cachedResults = result.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        cacheExpiresUtc = DateTime.UtcNow.AddSeconds(cachedResults.Values.All(value => value.HasValue) ? 60 : 10);
        Volatile.Write(ref lastStatus, status);
        return new Dictionary<string, bool?>(cachedResults, StringComparer.Ordinal);
    }

    private static async Task<string> DrainTail(StreamReader reader, CancellationToken token, bool keepOutput)
    {
        var tail = new StringBuilder();
        var buffer = new char[1024];
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if (!keepOutput) continue;
                tail.Append(buffer, 0, count);
                if (tail.Length > 65536) tail.Remove(0, tail.Length - 65536);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        return tail.ToString();
    }

    // Called before Windows Forms initialization and the resident-app mutex.
    // No output paths are accepted: the only result channel is this child's stdout.
    public static int RunHelper(string[] args)
    {
        if (args.Length != 5 || args[0] != HelperOption || !Guid.TryParseExact(args[1], "N", out _)
            || string.IsNullOrWhiteSpace(args[2]) || !Path.IsPathFullyQualified(args[2])
            || !SteamIds.Valid(args[3]) || args[4].Length > MaxPeers * 18)
            return 64;
        string[] ids = args[4].Split(',', StringSplitOptions.None);
        if (ids.Length is < 1 or > MaxPeers || ids.Any(id => !SteamIds.Valid(id))
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) return 64;
        var response = new Response
        {
            Version = ProtocolVersion,
            RequestId = args[1],
            Results = ids.ToDictionary(id => id, _ => (bool?)null, StringComparer.Ordinal),
            Status = "Steam 好友查询失败，好友状态未知"
        };
        // A native initialization/shutdown call cannot be cancelled safely. The
        // dedicated process is disposable, and must not outlive this deadline.
        using var watchdog = new System.Threading.Timer(_ => Environment.Exit(124), null,
            TimeSpan.FromSeconds(7), Timeout.InfiniteTimeSpan);
        try
        {
            var result = SteamFriendReader.Read(args[2], args[3], ids);
            response.Results = result.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            response.Status = SteamFriendReader.LastStatus;
        }
        catch (Exception) { }
        finally
        {
            try { SteamFriendReader.Shutdown(); } catch (Exception) { }
        }
        try
        {
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            // Separate a native diagnostic that did not end with a newline.
            output.Write("\n" + JsonSerializer.Serialize(response) + "\n");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 74; }
    }

    private sealed class Response
    {
        public Response() { }
        public int Version { get; set; }
        public string RequestId { get; set; } = "";
        public string Status { get; set; } = "";
        public Dictionary<string, bool?>? Results { get; set; }
    }
}
