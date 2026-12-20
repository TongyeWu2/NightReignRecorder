using NightReignRecorder.Core;
public static class LegacyPingTests
{
    static void Check(bool ok,string text){if(!ok)throw new Exception(text);}
    public static Task Run()
    {
        var tracker=new LegacyPingTracker();
        tracker.UpdateRoutes("one",new Dictionary<string,ulong>{{"A",1},{"B",2}});
        Check(tracker.Read("A",100)==null,"Unmeasured latency fabricated");
        tracker.Send(99,56,100);tracker.Receive(99,68,120);
        tracker.Send(1,57,100);tracker.Receive(1,68,120);
        Check(tracker.Read("A",120)==null && tracker.MatchedReplies==0,"Unrelated metadata accepted");
        tracker.Send(1,56,1000);tracker.Receive(1,68,1045);
        Check(tracker.Read("A",1045)?.PingMs==45 && tracker.Read("B",1045)==null,"Peer latency mixed");
        tracker.UpdateRoutes("one",new Dictionary<string,ulong>{{"A",1},{"B",2}});
        Check(tracker.Read("A",1050)?.PingMs==45,"Stable route reset samples");
        Check(tracker.Read("A",14000)==null,"Stale latency reused");
        tracker.Send(2,56,15000);tracker.Receive(2,68,15090);
        Check(tracker.Read("B",15100)?.PingMs==90,"Second peer missing");
        tracker.UpdateRoutes("two",new Dictionary<string,ulong>{{"A",1},{"B",2}});
        Check(tracker.Read("A",16000)==null && tracker.Read("B",16000)==null,"Next round reused old latency");
        tracker.Send(1,56,20000);tracker.Receive(1,68,19999);
        Check(tracker.Read("A",20000)==null,"Negative sample accepted");
        tracker.Send(1,56,21000);tracker.Receive(1,68,31001);
        Check(tracker.Read("A",31001)==null,"Unbounded delay accepted");
        tracker.UpdateRoutes("two",new Dictionary<string,ulong>{{"C",1}});
        Check(tracker.Read("A",32000)==null && tracker.Read("C",32000)==null,"Recycled endpoint reused previous player data");
        return Task.CompletedTask;
    }
}
