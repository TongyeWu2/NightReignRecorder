using System.Globalization;
using System.Runtime.InteropServices;
using NightReignRecorder.Core;

namespace NightReignRecorder;

/// <summary>
/// Reads regular-friend relationships from the logged-in Steam client, by SteamID64.
/// Call from the recorder's background refresh, using one SDK context for this process.
/// Unknown results remain null; profile names and nickname caches are never evidence.
/// API contract: https://partner.steamgames.com/doc/api/ISteamFriends#HasFriend
/// </summary>
internal static class SteamFriendReader
{
    private const int ImmediateFriendFlag = 0x04;
    private const int FriendRelationship = 3;
    private const string NightreignAppId = "2622380";
    private static readonly object Sync = new();
    private static IntPtr library;
    private static string libraryPath = "";
    private static bool initialized, stopped;
    private static DateTime retryAfterUtc;
    private static InitDelegate? init;
    private static VoidDelegate? shutdown;
    private static VoidDelegate? releaseThreadMemory;
    private static InterfaceDelegate? getFriends;
    private static InterfaceDelegate? getUser;
    private static LoggedOnDelegate? loggedOn;
    private static SteamIdDelegate? getSteamId;
    private static FriendCountDelegate? getFriendCount;
    private static RelationshipDelegate? getRelationship;
    private static HasFriendDelegate? hasFriend;

    // Diagnostic text deliberately excludes account IDs and local paths.
    public static string LastStatus { get; private set; } = "好友状态尚未读取";

    public static IReadOnlyDictionary<string, bool?> Read(string toolPath, string expectedSelfId, string[] peerIds, bool initializeEmpty = false)
    {
        var result = peerIds.Where(SteamIds.Valid).Distinct(StringComparer.Ordinal)
            .ToDictionary(id => id, _ => (bool?)null, StringComparer.Ordinal);
        if (result.Count == 0 && !initializeEmpty) return result;

        lock (Sync)
        {
            if (stopped) return result;
            if (!Environment.Is64BitProcess)
            {
                LastStatus = "好友读取需要 64 位程序";
                return result;
            }
            if (!SteamIds.Valid(expectedSelfId))
            {
                LastStatus = "请先确认本人 SteamID64";
                return result;
            }
            try
            {
                if (string.IsNullOrWhiteSpace(toolPath))
                {
                    LastStatus = "未找到可用的 Steam 组件";
                    return result;
                }
                string nativePath = Path.GetFileName(toolPath).Equals("steam_api64.dll",StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(toolPath) : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(toolPath))!, "steam_api64.dll");
                if (!File.Exists(nativePath))
                {
                    LastStatus = "Steam 组件文件缺失";
                    return result;
                }
                if (library != IntPtr.Zero && !string.Equals(nativePath, libraryPath, StringComparison.OrdinalIgnoreCase))
                    ShutdownCore();
                if (DateTime.UtcNow < retryAfterUtc) return result;
                if (library == IntPtr.Zero) Load(nativePath);
                if (!initialized)
                {
                    // Same supported initialization used by the original tool. This changes
                    // only this process's environment, never Steam files or the game process.
                    string? previousAppId = Environment.GetEnvironmentVariable("SteamAppId");
                    try
                    {
                        Environment.SetEnvironmentVariable("SteamAppId", NightreignAppId);
                        initialized = init!();
                    }
                    finally { Environment.SetEnvironmentVariable("SteamAppId", previousAppId); }
                    if (!initialized)
                    {
                        LastStatus = "Steam 好友接口暂不可用，请确认 Steam 已登录且权限一致";
                        retryAfterUtc = DateTime.UtcNow.AddSeconds(30);
                        return result;
                    }
                }

                IntPtr user = getUser!();
                IntPtr friends = getFriends!();
                if (user == IntPtr.Zero || friends == IntPtr.Zero || !loggedOn!(user))
                {
                    LastStatus = "Steam 当前未登录，好友状态未知";
                    return result;
                }
                ulong actualSelfId = getSteamId!(user);
                if (actualSelfId.ToString(CultureInfo.InvariantCulture) != expectedSelfId)
                {
                    LastStatus = "当前 Steam 账号与本人设置不一致，好友状态未知";
                    return result;
                }
                if (getFriendCount!(friends, ImmediateFriendFlag) < 0)
                {
                    LastStatus = "Steam 好友列表尚不可用";
                    return result;
                }

                foreach (string id in result.Keys.ToArray())
                {
                    ulong peer = ulong.Parse(id, CultureInfo.InvariantCulture);
                    if (peer == actualSelfId) continue;
                    int relationship = getRelationship!(friends, peer);
                    bool regularFriend = hasFriend!(friends, peer, ImmediateFriendFlag);
                    // Do not turn an unsupported or inconsistent native response into 'not friend'.
                    if (relationship is >= 0 and < 8 && regularFriend == (relationship == FriendRelationship))
                        result[id] = regularFriend;
                }
                // A Steam account switch during the batch invalidates the complete snapshot.
                if (!loggedOn!(user) || getSteamId!(user) != actualSelfId)
                {
                    foreach (string id in result.Keys.ToArray()) result[id] = null;
                    LastStatus = "Steam 账号正在切换，好友状态未知";
                    return result;
                }
                LastStatus = result.Values.Any(value => value == null) ? "部分好友状态未知" : "好友状态来自当前 Steam 客户端";
                return result;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                foreach (string id in result.Keys.ToArray()) result[id] = null;
                LastStatus = "Steam 好友接口读取失败，好友状态未知";
                retryAfterUtc = DateTime.UtcNow.AddSeconds(30);
                return result;
            }
            finally
            {
                if (initialized) releaseThreadMemory?.Invoke();
            }
        }
    }

    // Call once during recorder shutdown, after background refreshes have stopped.
    // This releases this process's SDK context; it never closes Steam or the game.
    public static void Shutdown()
    {
        lock (Sync) { stopped = true; ShutdownCore(); }
    }

    internal static IntPtr VerifiedLibrary(string expectedSelfId)
    {
        lock(Sync)
        {
            if(!initialized || library==IntPtr.Zero || getUser==null || loggedOn==null || getSteamId==null)return IntPtr.Zero;
            var user=getUser();
            return user!=IntPtr.Zero && loggedOn(user) && getSteamId(user).ToString(CultureInfo.InvariantCulture)==expectedSelfId ? library : IntPtr.Zero;
        }
    }
    private static void Load(string path)
    {
        library = NativeLibrary.Load(path);
        libraryPath = path;
        try
        {
            T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
            init = Export<InitDelegate>("SteamAPI_Init");
            shutdown = Export<VoidDelegate>("SteamAPI_Shutdown");
            releaseThreadMemory = Export<VoidDelegate>("SteamAPI_ReleaseCurrentThreadMemory");
            getFriends = new[]{"SteamAPI_SteamFriends_v018","SteamAPI_SteamFriends_v017"}.Select(name=>NativeLibrary.TryGetExport(library,name,out var address)?Marshal.GetDelegateForFunctionPointer<InterfaceDelegate>(address):null).FirstOrDefault(value=>value!=null) ?? throw new EntryPointNotFoundException("Steam friends interface unavailable");
            getUser = new[]{"SteamAPI_SteamUser_v023","SteamAPI_SteamUser_v022","SteamAPI_SteamUser_v021"}.Select(name=>NativeLibrary.TryGetExport(library,name,out var address)?Marshal.GetDelegateForFunctionPointer<InterfaceDelegate>(address):null).FirstOrDefault(value=>value!=null) ?? throw new EntryPointNotFoundException("Steam user interface unavailable");
            loggedOn = Export<LoggedOnDelegate>("SteamAPI_ISteamUser_BLoggedOn");
            getSteamId = Export<SteamIdDelegate>("SteamAPI_ISteamUser_GetSteamID");
            getFriendCount = Export<FriendCountDelegate>("SteamAPI_ISteamFriends_GetFriendCount");
            getRelationship = Export<RelationshipDelegate>("SteamAPI_ISteamFriends_GetFriendRelationship");
            hasFriend = Export<HasFriendDelegate>("SteamAPI_ISteamFriends_HasFriend");
        }
        catch
        {
            ShutdownCore();
            throw;
        }
    }

    private static void ShutdownCore()
    {
        if (initialized) shutdown?.Invoke();
        initialized = false;
        init = null;
        shutdown = null;
        releaseThreadMemory = null;
        getFriends = null;
        getUser = null;
        loggedOn = null;
        getSteamId = null;
        getFriendCount = null;
        getRelationship = null;
        hasFriend = null;
        if (library != IntPtr.Zero) NativeLibrary.Free(library);
        library = IntPtr.Zero;
        libraryPath = "";
        retryAfterUtc = default;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool InitDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VoidDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr InterfaceDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool LoggedOnDelegate(IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong SteamIdDelegate(IntPtr user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FriendCountDelegate(IntPtr friends, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RelationshipDelegate(IntPtr friends, ulong steamId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool HasFriendDelegate(IntPtr friends, ulong steamId, int flags);
}
