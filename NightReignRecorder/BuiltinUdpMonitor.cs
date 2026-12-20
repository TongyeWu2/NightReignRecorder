using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using NightReignRecorder.Core;

namespace NightReignRecorder;
/// <summary>Own ETW session; filters existing UDP metadata to SDK-identified peer endpoints. No payload capture.</summary>
internal sealed class BuiltinUdpMonitor:IDisposable
{
    readonly LegacyPingTracker tracker;
    readonly HashSet<int> owners;
    TraceEventSession? trace;
    Task? processing;
    long sent,received;
    DateTime retryAfter;
    public bool Running=>trace!=null && processing is {IsCompleted:false};
    public string Status{get;private set;}="等待 P2P 连接";
    public long Sends=>Interlocked.Read(ref sent);
    public long Receives=>Interlocked.Read(ref received);
    public BuiltinUdpMonitor(int gamePid,LegacyPingTracker tracker)
    {
        this.tracker=tracker;owners=[gamePid];
        foreach(var p in Process.GetProcessesByName("steam")){using(p)owners.Add(p.Id);}
    }
    public void EnsureStarted()
    {
        if(Running || DateTime.UtcNow<retryAfter)return;
        if(trace!=null){trace.Dispose();trace=null;}
        if(!(TraceEventSession.IsElevated()??false)){Status="内置延迟需要管理员权限";return;}
        try
        {
            trace=new TraceEventSession("NightReignRecorder-P2P-"+Environment.ProcessId){StopOnDispose=true};
            trace.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            trace.Source.Kernel.UdpIpSend+=Send;
            trace.Source.Kernel.UdpIpRecv+=Receive;
            var current=trace;
            processing=Task.Factory.StartNew(()=>{try{current.Source.Process();}catch(Exception){Status="内置网络监听已停止";}},CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            Status="内置 P2P 已自动连接，等待延迟样本";
        }
        catch(Exception)
        {trace?.Dispose();trace=null;retryAfter=DateTime.UtcNow.AddSeconds(15);Status="内置网络监听未启动，请以管理员身份启动";}
    }
    void Send(UdpIpTraceData packet)
    {
        if(!owners.Contains(packet.ProcessID) || packet.size!=56 || packet.daddr.AddressFamily!=AddressFamily.InterNetwork)return;
        ulong endpoint=((ulong)(ushort)packet.dport<<32)|BitConverter.ToUInt32(packet.daddr.GetAddressBytes(),0);
        if(!tracker.Tracks(endpoint))return;
        Interlocked.Increment(ref sent);
        tracker.Send(endpoint,packet.size,packet.TimeStamp.ToUniversalTime().Ticks/(double)TimeSpan.TicksPerMillisecond);
    }
    void Receive(UdpIpTraceData packet)
    {
        if((!owners.Contains(packet.ProcessID)&&packet.ProcessID is not (0 or -1 or 4)) || packet.size!=68 || packet.saddr.AddressFamily!=AddressFamily.InterNetwork)return;
        ulong endpoint=((ulong)(ushort)packet.sport<<32)|BitConverter.ToUInt32(packet.saddr.GetAddressBytes(),0);
        if(!tracker.Tracks(endpoint))return;
        Interlocked.Increment(ref received);
        tracker.Receive(endpoint,packet.size,packet.TimeStamp.ToUniversalTime().Ticks/(double)TimeSpan.TicksPerMillisecond);
    }
    public void Dispose()
    {
        var previous=trace;trace=null;
        if(previous!=null){try{previous.Dispose();}catch(Exception){}}
    }
}
