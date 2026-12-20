using System.Diagnostics;
using System.Text;
using System.Text.Json;
using NightReignRecorder.Core;

namespace NightReignRecorder;
internal static class BuiltinP2PWorker
{
    public const string Option="--p2p-monitor";
    public static int Run(string[] args)
    {
        if(args.Length!=7 || args[0]!=Option || !Guid.TryParseExact(args[1],"N",out _) || !Path.IsPathFullyQualified(args[2])
            || !Path.GetFileName(args[2]).Equals("steam_api64.dll",StringComparison.OrdinalIgnoreCase) || !File.Exists(args[2])
            || !SteamIds.Valid(args[3]) || !int.TryParse(args[4],out int gamePid) || !int.TryParse(args[5],out int parentPid)
            || !long.TryParse(args[6],out long startTicks))return 64;
        try
        {
            using var game=Process.GetProcessById(gamePid);using var parent=Process.GetProcessById(parentPid);
            if(!game.ProcessName.Equals("nightreign",StringComparison.OrdinalIgnoreCase)
                || !(parent.ProcessName.Equals("NightReignRecorder",StringComparison.OrdinalIgnoreCase)||parent.ProcessName.Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                || game.StartTime.ToUniversalTime().Ticks!=startTicks)return 64;
            using var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
            using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
            using var stop=new CancellationTokenSource();
            BuiltinP2PRequest latest=new(1,args[1],"",[]);
            var tracker=new LegacyPingTracker();
            using var udp=new BuiltinUdpMonitor(gamePid,tracker);
            long progress=Environment.TickCount64;
            bool Alive(){try{return !game.HasExited&&!parent.HasExited;}catch(InvalidOperationException){return false;}}
            using var watchdog=new System.Threading.Timer(_=>
            {
                if(Alive()&&!stop.IsCancellationRequested&&Environment.TickCount64-Interlocked.Read(ref progress)<12000)return;
                try{udp.Dispose();}catch(Exception){}
                Environment.Exit(0); // The helper must never keep Steam's game session alive after game/parent exit.
            },null,1000,1000);
            _=Task.Run(async()=>
            {
                try
                {
                    while(!stop.IsCancellationRequested)
                    {
                        var line=await input.ReadLineAsync(stop.Token);
                        if(line==null)break;
                        if(line.Length>8192)break;
                        var request=JsonSerializer.Deserialize<BuiltinP2PRequest>(line);
                        if(request is not {Version:1} || request.Nonce!=args[1] || request.SessionKey.Length>512
                            || request.Ids.Length>2 || request.Ids.Any(id=>!SteamIds.Valid(id)||id==args[3])
                            || request.Ids.Distinct(StringComparer.Ordinal).Count()!=request.Ids.Length)break;
                        Volatile.Write(ref latest,request);
                    }
                }
                catch(Exception ex)when(ex is IOException or ObjectDisposedException or OperationCanceledException or JsonException){}
                finally{stop.Cancel();}
            });
            SteamNetworkSdk? sdk=null;IntPtr loaded=IntPtr.Zero;
            while(Alive()&&!stop.IsCancellationRequested)
            {
                Interlocked.Exchange(ref progress,Environment.TickCount64);
                var request=Volatile.Read(ref latest);
                var friends=SteamFriendReader.Read(args[2],args[3],request.Ids,initializeEmpty:true);
                var library=SteamFriendReader.VerifiedLibrary(args[3]);
                if(library!=IntPtr.Zero && (sdk==null||loaded!=library)){sdk=new(library);loaded=library;}
                if(library!=IntPtr.Zero)sdk?.Tick();
                var connections=library!=IntPtr.Zero&&sdk!=null
                    ? request.Ids.Select(id=>sdk.Read(id,friends.GetValueOrDefault(id))).ToArray():[];
                tracker.UpdateRoutes(request.SessionKey,connections.Where(c=>c.Endpoint.HasValue).ToDictionary(c=>c.SteamId,c=>c.Endpoint!.Value));
                if(connections.Any(c=>c.Endpoint.HasValue))udp.EnsureStarted();
                double now=DateTime.UtcNow.Ticks/(double)TimeSpan.TicksPerMillisecond;
                var peers=request.Ids.Select(id=>
                {
                    var connection=connections.FirstOrDefault(c=>c.SteamId==id);
                    var estimate=connection?.Legacy==true?tracker.Read(id,now):null;
                    var ping=connection?.PingMs??estimate?.PingMs;
                    string source=connection?.Legacy==true
                        ? connection.Relay?"内置 P2P · 中继链路估算":"内置 P2P · 链路估算"
                        :"内置 Steam 连接状态";
                    return new PeerTelemetry(id,ping,null,connection?.Quality??estimate?.Quality,source,DateTime.UtcNow,friends.GetValueOrDefault(id));
                }).ToArray();
                int measured=peers.Count(p=>p.PingMs.HasValue),legacy=connections.Count(c=>c.Legacy);
                string status=library==IntPtr.Zero?SteamFriendReader.LastStatus
                    : measured>0?$"内置延迟已测得 {measured}/{request.Ids.Length} 位队友"
                    : legacy>0?udp.Status
                    : request.Ids.Length>0?"已自动连接 Steam，等待连接数据":"已自动连接 Steam，等待队友";
                var response=new BuiltinP2PResponse(1,args[1],request.SessionKey,peers,status,library!=IntPtr.Zero,udp.Running,legacy,tracker.MatchedReplies,udp.Sends,udp.Receives);
                output.WriteLine("\n"+JsonSerializer.Serialize(response));
                Interlocked.Exchange(ref progress,Environment.TickCount64);
                if(stop.Token.WaitHandle.WaitOne(1000))break;
            }
            stop.Cancel();return 0;
        }
        catch(Exception){return 74;}
        finally{try{SteamFriendReader.Shutdown();}catch(Exception){}}
    }
}
