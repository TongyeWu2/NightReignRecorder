namespace NightReignRecorder.Core;

public sealed record LegacyPingEstimate(double PingMs,double? Quality);
/// <summary>Correlates only already-existing 56/68-byte STUN metadata; never sends or decodes packets.</summary>
public sealed class LegacyPingTracker
{
    sealed class Sample
    {
        public double? Sent,First,LastReceive,LastPing;
        public readonly Queue<double> Values=new();
    }
    readonly object gate=new();
    readonly Dictionary<ulong,Sample> samples=[];
    Dictionary<string,ulong> routes=[];
    string session="";
    public long MatchedReplies {get;private set;}
    public void UpdateRoutes(string sessionKey,IReadOnlyDictionary<string,ulong> current)
    {
        lock(gate)
        {
            if(session==sessionKey && routes.Count==current.Count && current.All(p=>routes.GetValueOrDefault(p.Key)==p.Value))return;
            session=sessionKey;routes=new(current,StringComparer.Ordinal);samples.Clear();
            foreach(var endpoint in routes.Values.Distinct())samples[endpoint]=new();
        }
    }
    public bool Tracks(ulong endpoint){lock(gate)return samples.ContainsKey(endpoint);}
    public void Send(ulong endpoint,int size,double milliseconds)
    {
        if(size!=56 || !double.IsFinite(milliseconds))return;
        lock(gate)
        {
            if(!samples.TryGetValue(endpoint,out var sample))return;
            sample.First??=milliseconds;
            if(sample.Sent==null || milliseconds-sample.First<10_000 || milliseconds-sample.Sent>3_000)sample.Sent=milliseconds;
        }
    }
    public void Receive(ulong endpoint,int size,double milliseconds)
    {
        if(size!=68 || !double.IsFinite(milliseconds))return;
        lock(gate)
        {
            if(!samples.TryGetValue(endpoint,out var s) || s.Sent is not {} sent)return;
            double ping=milliseconds-sent;s.Sent=null;
            if(ping<=0 || ping>10_000)return;
            s.LastPing=ping;s.LastReceive=milliseconds;s.Values.Enqueue(ping);
            while(s.Values.Count>10)s.Values.Dequeue();
            MatchedReplies++;
        }
    }
    public LegacyPingEstimate? Read(string steamId,double now)
    {
        lock(gate)
        {
            if(!routes.TryGetValue(steamId,out var endpoint) || !samples.TryGetValue(endpoint,out var s)
                || s.LastPing is not {} ping || s.LastReceive is not {} received || now<received || now-received>12_000)return null;
            double? quality=null;
            if(s.Values.Count>=2){double mean=s.Values.Average();double jitter=Math.Sqrt(s.Values.Average(p=>(p-mean)*(p-mean)));quality=1/(1+0.01*jitter);}
            return new(ping,quality);
        }
    }
}
