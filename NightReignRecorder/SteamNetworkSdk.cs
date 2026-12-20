using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NightReignRecorder.Core;

namespace NightReignRecorder;
internal sealed record SteamConnection(string SteamId,double? PingMs,double? Quality,ulong? Endpoint,bool Legacy,bool Relay,bool? IsFriend);
/// <summary>Read-only documented flat Steam APIs. All native output buffers belong to this helper process.</summary>
internal sealed class SteamNetworkSdk
{
    readonly Getter? messages,networking;
    readonly SessionInfo? sessionInfo;
    readonly OldSession? oldSession;
    readonly SetIdentity? setIdentity;
    readonly Callback? callbacks;
    readonly Getter? utils;
    readonly ServerTime? serverTime;
    public SteamNetworkSdk(IntPtr library)
    {
        T? Get<T>(string name) where T:Delegate=>NativeLibrary.TryGetExport(library,name,out var p)?Marshal.GetDelegateForFunctionPointer<T>(p):null;
        messages=Get<Getter>("SteamAPI_SteamNetworkingMessages_SteamAPI_v002");
        networking=Get<Getter>("SteamAPI_SteamNetworking_v006");
        sessionInfo=Get<SessionInfo>("SteamAPI_ISteamNetworkingMessages_GetSessionConnectionInfo");
        oldSession=Get<OldSession>("SteamAPI_ISteamNetworking_GetP2PSessionState");
        setIdentity=Get<SetIdentity>("SteamAPI_SteamNetworkingIdentity_SetSteamID64");
        callbacks=Get<Callback>("SteamAPI_RunCallbacks");
        utils=Get<Getter>("SteamAPI_SteamUtils_v010")??Get<Getter>("SteamAPI_SteamUtils_v011");
        serverTime=Get<ServerTime>("SteamAPI_ISteamUtils_GetServerRealTime");
    }
    public void Tick()
    {
        callbacks?.Invoke();
        if(utils!=null && serverTime!=null){var api=utils();if(api!=IntPtr.Zero)_=serverTime(api);}
    }
    public SteamConnection Read(string id,bool? friend)
    {
        using var identity=new NativeBuffer(136);using var info=new NativeBuffer(2048);
        using var realtime=new NativeBuffer(2048);using var old=new NativeBuffer(256);
        ulong steamId=ulong.Parse(id);
        if(messages!=null && sessionInfo!=null && setIdentity!=null)
        {
            var api=messages();
            if(api!=IntPtr.Zero)
            {
                setIdentity(identity.Pointer,steamId);
                int state=sessionInfo(api,identity.Pointer,info.Pointer,realtime.Pointer);
                if(state==3)
                {
                    int ping=Marshal.ReadInt32(realtime.Pointer,4);
                    float quality=BitConverter.Int32BitsToSingle(Marshal.ReadInt32(realtime.Pointer,8));
                    return new(id,ping is >=0 and <=10000?ping:null,float.IsFinite(quality)&&quality is >=0 and <=1?quality:null,null,false,false,friend);
                }
            }
        }
        if(networking!=null && oldSession!=null)
        {
            var api=networking();
            if(api!=IntPtr.Zero && oldSession(api,steamId,old.Pointer) && Marshal.ReadByte(old.Pointer,2)==0
                && (Marshal.ReadByte(old.Pointer,0)!=0 || Marshal.ReadByte(old.Pointer,1)!=0))
            {
                uint ip=unchecked((uint)Marshal.ReadInt32(old.Pointer,12));
                ushort port=unchecked((ushort)Marshal.ReadInt16(old.Pointer,16));
                ulong? endpoint=ip!=0 && port!=0 ? ((ulong)port<<32)|BinaryPrimitives.ReverseEndianness(ip):null;
                return new(id,null,null,endpoint,true,Marshal.ReadByte(old.Pointer,3)!=0,friend);
            }
        }
        return new(id,null,null,null,false,false,friend);
    }
    sealed class NativeBuffer:IDisposable
    {
        public IntPtr Pointer{get;}
        public NativeBuffer(int size){Pointer=Marshal.AllocHGlobal(size);Marshal.Copy(new byte[size],0,Pointer,size);}
        public void Dispose()=>Marshal.FreeHGlobal(Pointer);
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate IntPtr Getter();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate void Callback();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate uint ServerTime(IntPtr utils);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate void SetIdentity(IntPtr identity,ulong steamId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]delegate int SessionInfo(IntPtr api,IntPtr identity,IntPtr info,IntPtr realtime);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)][return:MarshalAs(UnmanagedType.I1)]
    delegate bool OldSession(IntPtr api,ulong steamId,IntPtr session);
}
