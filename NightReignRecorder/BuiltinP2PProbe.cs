using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using NightReignRecorder.Core;
namespace NightReignRecorder;
internal static class BuiltinP2PProbe
{
    public static int Run(string[] args)
    {
        if(args.Length!=4 || args[0]!="--network-check" || !int.TryParse(args[3],out int seconds) || seconds is <5 or >60)return 64;
        string data=Path.GetFullPath(args[1]),output=Path.GetFullPath(args[2]);
        var config=JsonStore.Read(Path.Combine(data,"config.json"),()=>new AppConfig());
        string self=config.SelfId;
        if(!SteamIds.Valid(self))
        {
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            self=SteamIds.FromAccount(unchecked((uint)Convert.ToInt64(key?.GetValue("ActiveUser")??0)));
        }
        var players=new ArchiveStore(Path.Combine(data,"encounters.json")).Snapshot.Encounters.OrderByDescending(e=>e.StartedUtc).FirstOrDefault(e=>e.Players.Count>0)?.Players??[];
        string[] ids=players.Select(p=>p.SteamId).Distinct().Take(2).ToArray();
        using var monitor=new BuiltinP2PMonitor();
        int? worker=null;int measured=0;
        try
        {
            for(int i=0;i<seconds;i++)
            {
                using var game=Process.GetProcessesByName("nightreign").FirstOrDefault();
                int pid=game?.Id??0;
                monitor.Update(pid,self,ids,"read-only-network-probe",config.ToolPath,config.SteamPath);
                var values=monitor.Read(ids);var diagnostic=monitor.Diagnostics;
                worker=monitor.WorkerProcessId;
                measured=values.Values.Count(p=>p.PingMs.HasValue);
                var report=new{CheckedUtc=DateTime.UtcNow,Version=typeof(BuiltinP2PProbe).Assembly.GetName().Version?.ToString(),GameRunning=pid>0,
                    PeerCount=ids.Length,PingRead=measured,FriendKnown=values.Values.Count(p=>p.IsFriend!=null),monitor.Attached,
                    Worker=worker,Status=monitor.Status,EtwRunning=diagnostic?.EtwRunning,LegacyPeers=diagnostic?.LegacyPeers,
                    Samples=diagnostic?.Samples,Sends=diagnostic?.Sends,Receives=diagnostic?.Receives,
                    Pings=ids.Select((id,n)=>new{Index=n+1,PingMs=values.GetValueOrDefault(id)?.PingMs,Source=values.GetValueOrDefault(id)?.Source}).ToArray(),
                    SdkFromGame=SteamSdkLocator.Find(config.ToolPath,config.SteamPath)?.Contains("steamapps",StringComparison.OrdinalIgnoreCase)==true,
                    NoCloudRequests=true,NoArchiveWrites=true};
                JsonStore.Write(output,report);
                Thread.Sleep(1000);
            }
        }
        finally{monitor.Stop();Thread.Sleep(2500);}
        return measured>0?0:2;
    }
}
