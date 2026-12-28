using NightReignRecorder.Core;

internal static class RosterSwitchTests
{
    public static Task Run(string root)
    {
        root=Path.Combine(root,"run-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        string a=SteamIds.FromAccount(41001),b=SteamIds.FromAccount(41002),c=SteamIds.FromAccount(41003);
        var now=DateTime.UtcNow;
        EncounterPlayer P(string id)=>new(id,id==a?"A":id==b?"B":"C");
        static void Check(bool value,string message){if(!value)throw new Exception(message);}
        ArchiveStore Store(string name)=>new(Path.Combine(root,name+".json"));
        {
            var store=Store("same-key");var monitor=new RoundMonitor(store);
            monitor.Observe(new("match",[a,b],true,""),true,[P(a),P(b)],now);
            monitor.Observe(new("match",[a],true,""),true,[P(a)],now.AddSeconds(30));
            Check(store.Find("match")!.Players.Count==2,"A short disconnect dropped a real teammate");
            monitor.Observe(new("match",[a,c],true,""),true,[P(a),P(c)],now.AddSeconds(45));
            var current=store.Find("match")!;
            Check(current.Players.Select(p=>p.SteamId).Order().SequenceEqual(new[]{a,c}.Order()) && current.PartyIds.Count==2,"Same-key matching accumulated three participants");
            Check(store.History(b).Count==0,"Replaced matching candidate counted as played together");
            monitor.Observe(new("",[],true,""),true,[],now.AddSeconds(100));
            var ended=monitor.Observe(new("",[],true,""),true,[],now.AddSeconds(145));
            Check(ended.Single().Players.Count==2 && ended[0].Players.All(p=>p.SteamId!=b),"End review still contains replaced player");
        }
        {
            var store=Store("reconnect-alias");var monitor=new RoundMonitor(store);
            monitor.Observe(new("old",[a,b],true,""),true,[P(a),P(b)],now);
            monitor.Observe(new("",[],true,""),true,[],now.AddSeconds(25));
            monitor.Observe(new("new",[a],true,""),true,[P(a)],now.AddSeconds(39));
            Check(store.SessionKey("new")=="old","Short reconnect not associated with open match");
            monitor.Observe(new(store.SessionKey("new"),[a,c],true,""),true,[P(a),P(c)],now.AddSeconds(41));
            Check(store.Snapshot.Encounters.Count==1 && store.Find("old")!.Players.Select(p=>p.SteamId).Order().SequenceEqual(new[]{a,c}.Order()),"Aliased round accumulated the failed party");
            Check(store.History(b).Count==0 && new ArchiveStore(Path.Combine(root,"reconnect-alias.json")).Find("old")!.Players.Count==2,"Roster replacement or count not durable");
        }
        {
            var store=Store("blacklisted-party");var monitor=new RoundMonitor(store);
            monitor.Observe(new("party",[a,b],true,""),true,[P(b)],now); // A is a blacklisted friend.
            monitor.Observe(new("party",[a],true,""),true,[],now.AddSeconds(1));
            Check(store.Find("party")!.Players.Single().SteamId==b,"Disconnect alone dropped known eligible player");
            monitor.Observe(new("party",[a,c],true,""),true,[P(c)],now.AddSeconds(2));
            Check(store.Find("party")!.Players.Single().SteamId==c && store.History(a).Count==0 && store.History(b).Count==0,"Blacklist filtering hid a physical roster replacement");
            monitor.Observe(new("party",[a,c],true,""),true,[],now.AddSeconds(3)); // Both now filtered.
            Check(store.Find("party")!.Players.Count==0 && monitor.FinishNow(now.AddSeconds(4))==null && store.PendingCount==0,"All filtered members created an empty evaluation prompt");
            store.Observe("empty-before-exit",[P(a)],now);store.Observe("empty-before-exit",[],now,[a]);
            Check(store.RecoverInterrupted("",now.AddSeconds(10))==0 && store.PendingCount==0 && store.Find("empty-before-exit")!.ReviewState=="skipped","Restart recovered an empty filtered roster as pending");
        }
        {
            var store=Store("physical-reconnect");var monitor=new RoundMonitor(store);
            monitor.Observe(new("old",[a,b],true,""),true,[P(a),P(b)],now);
            monitor.Observe(new("old",[a,c],true,""),true,[P(c)],now.AddSeconds(1)); // A is now filtered.
            monitor.Observe(new("",[],true,""),true,[],now.AddSeconds(2));
            var ended=monitor.Observe(new("other",[b],true,""),true,[P(b)],now.AddSeconds(3));
            Check(ended.Count==1 && store.SessionKey("other")=="other" && store.Snapshot.Encounters.Count==2,"Former failed candidate incorrectly reconnected through accumulated membership");
        }
        {
            var store=Store("raw-ambiguity");var monitor=new RoundMonitor(store);
            monitor.Observe(new("known",[a,b],true,""),true,[P(a),P(b)],now);
            Check(monitor.Observe(new("known",[a,b,c],true,""),true,[P(a),P(b),P(c)],now.AddSeconds(10)).Count==0 && store.Find("known")!.Players.Count==2,"Raw over-capacity connections entered archive");
            bool rejected=false;try{store.Observe("bad",[P(a),P(b),P(c)],now);}catch(ArgumentException){rejected=true;}
            Check(rejected && store.Find("bad")==null,"Archive arbitrarily truncated three unconfirmed connections");
            var logDir=Path.Combine(root,"logs");Directory.CreateDirectory(logDir);var log=Path.Combine(logDir,"console_log.txt");
            string Begin(string id,int n)=>"["+now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+"] "+$"00001000 nightreign.exe:10 > IClientUser::BeginAuthSession( 252, [U:1:{ulong.Parse(id)-SteamIds.Base}], 252 bytes [...], ) = 0, \n";
            File.WriteAllText(log,Begin(a,1)+Begin(b,2)+Begin(c,3));
            var reader=new SteamLogReader(Path.Combine(logDir,"ipc_SteamClient.log"),new SessionEngine{SelfId=SteamIds.FromAccount(999)});
            var uncertain=reader.Poll("game",now.AddMinutes(-1));
            Check(!uncertain.Ready && uncertain.PartyUncertain && uncertain.CandidateCount==3 && uncertain.Ids.Length==0,"Unconfirmed three-person list exposed to UI/SDK");
            File.AppendAllText(log,"["+now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+"] "+$"00002000 nightreign.exe:10 > IClientUser::EndAuthSession( [U:1:{ulong.Parse(b)-SteamIds.Base}], )\n");
            var resumed=reader.Poll("game",now.AddMinutes(-1));
            Check(resumed.Ready && !resumed.PartyUncertain && resumed.Ids.Order().SequenceEqual(new[]{a,c}.Order()),"Delayed old auth end did not restore actual current roster");
        }
        {
            var store=Store("late-blacklist");store.Observe("live",[P(a),P(b)],now);store.Observe("live",[P(b)],now.AddSeconds(1));
            store.ExcludeActivePlayers("live",[a]);
            Check(store.Finish("live",now.AddSeconds(2),"end")!.Players.Single().SteamId==b && store.History(a).Count==0,"Blacklisting a disconnected retained player did not filter the final review");
        }
        {
            var path=Path.Combine(root,"legacy-active.json");var data=new ArchiveData();data.Encounters.Add(new(){Key="legacy",StartedUtc=now,Players=[P(a),P(b),P(c)]});JsonStore.Write(path,data);
            var store=new ArchiveStore(path);store.Observe("legacy",[P(a),P(c)],now);
            Check(store.Find("legacy")!.Players.Select(p=>p.SteamId).Order().SequenceEqual(new[]{a,c}.Order()),"Existing active three-person roster not corrected by verified connections");
        }
        return Task.CompletedTask;
    }
}
