using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using NightReignRecorder.Core;

namespace NightReignRecorder;
internal sealed class BuiltinP2PMonitor:IDisposable
{
    Process? worker;
    CancellationTokenSource? lifetime;
    Task? writing;
    string workerKey="",nonce="",session="",sdkConfig="",sdkFile="";
    string[] ids=[];
    DateTime retryAfter,lastSeen,sdkChecked;
    BuiltinP2PResponse? response;
    string status="等待游戏启动，延迟检测将自动连接";
    public string Status=>Volatile.Read(ref status);
    public bool Attached=>DateTime.UtcNow-lastSeen<TimeSpan.FromSeconds(6)&&Volatile.Read(ref response)?.Attached==true;
    public BuiltinP2PResponse? Diagnostics=>Volatile.Read(ref response);
    public int? WorkerProcessId {get;private set;}
    public void Update(int gamePid,string self,string[] peers,string key,string legacyTool,string steamPath)
    {
        if(gamePid<=0){Stop();Volatile.Write(ref status,"等待游戏启动，延迟检测将自动连接");return;}
        if(!SteamIds.Valid(self)){Stop();Volatile.Write(ref status,"等待 Steam 登录账号");return;}
        ids=peers.Where(id=>SteamIds.Valid(id)&&id!=self).Distinct(StringComparer.Ordinal).Take(2).Order(StringComparer.Ordinal).ToArray();
        session=key;
        string config=legacyTool+"\n"+steamPath;
        if(config!=sdkConfig || DateTime.UtcNow-sdkChecked>TimeSpan.FromMinutes(5))
        {sdkConfig=config;sdkChecked=DateTime.UtcNow;sdkFile=SteamSdkLocator.Find(legacyTool,steamPath)??"";}
        if(sdkFile==""){Volatile.Write(ref status,"未找到 Steam 组件，请确认游戏安装目录");return;}
        string expected=gamePid+"\n"+self+"\n"+sdkFile;
        if(worker!=null)
        {
            try{if(worker.HasExited || workerKey!=expected){Stop();retryAfter=DateTime.UtcNow.AddSeconds(2);}}
            catch(InvalidOperationException){Stop();}
        }
        if(worker==null)
        {
            if(DateTime.UtcNow<retryAfter)return;
            try{Start(gamePid,self,expected);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
            {Stop();retryAfter=DateTime.UtcNow.AddSeconds(15);Volatile.Write(ref status,"内置连接暂不可用，稍后自动重连");return;}
        }
        var current=worker;var token=lifetime!.Token;
        if(current!=null && (writing==null||writing.IsCompleted))
        {
            var request=new BuiltinP2PRequest(1,nonce,session,ids);
            string line=JsonSerializer.Serialize(request);
            writing=Task.Run(async()=>{try{await current.StandardInput.WriteLineAsync(line.AsMemory(),token);}catch(Exception ex)when(ex is IOException or InvalidOperationException or OperationCanceledException or ObjectDisposedException){}});
        }
    }
    void Start(int gamePid,string self,string expected)
    {
        using var game=Process.GetProcessById(gamePid);
        long ticks=game.StartTime.ToUniversalTime().Ticks;
        nonce=Guid.NewGuid().ToString("N");string currentNonce=nonce;
        var executable=Environment.ProcessPath??throw new InvalidOperationException();
        var start=new ProcessStartInfo(executable)
        {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false),WorkingDirectory=AppContext.BaseDirectory};
        if(Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach(string value in new[]{BuiltinP2PWorker.Option,nonce,sdkFile,self,gamePid.ToString(),Environment.ProcessId.ToString(),ticks.ToString()})start.ArgumentList.Add(value);
        var created=new Process{StartInfo=start};
        if(!created.Start())throw new IOException("Unable to start built-in monitor");
        created.StandardInput.AutoFlush=true;worker=created;WorkerProcessId=created.Id;workerKey=expected;
        lifetime=new();var token=lifetime.Token;
        Volatile.Write(ref status,"正在自动连接 Steam 与游戏");
        _=Task.Run(async()=>
        {
            try
            {
                while(!token.IsCancellationRequested)
                {
                    string? line=await created.StandardOutput.ReadLineAsync(token);if(line==null)break;
                    if(line.Length>16384 || !line.StartsWith("{\"Version\":",StringComparison.Ordinal))continue;
                    BuiltinP2PResponse? read;
                    try{read=JsonSerializer.Deserialize<BuiltinP2PResponse>(line);}catch(JsonException){continue;}
                    if(nonce!=currentNonce || !Valid(read,currentNonce,session,ids))continue;
                    Volatile.Write(ref response,read);lastSeen=DateTime.UtcNow;Volatile.Write(ref status,read!.Status);
                }
            }
            catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){}
        });
        _=Task.Run(async()=>{var buffer=new char[4096];try{while(await created.StandardError.ReadAsync(buffer.AsMemory(),token)>0){}}catch(Exception ex)when(ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){}});
    }
    internal static bool Valid(BuiltinP2PResponse? read,string nonce,string session,string[] ids)
    {
        return read is {Version:1} && read.Nonce==nonce && read.SessionKey==session && read.Status is {Length:>0 and <=256}
            && read.Peers!=null && read.Peers.Length==ids.Length && read.Peers.All(p=>p!=null) && read.Peers.Select(p=>p.SteamId).Distinct(StringComparer.Ordinal).Count()==ids.Length
            && read.Peers.All(p=>ids.Contains(p.SteamId,StringComparer.Ordinal) && p.Source is {Length:<=128}
                && (p.PingMs==null||double.IsFinite(p.PingMs.Value)&&p.PingMs is >=0 and <=10000)
                && (p.Quality==null||double.IsFinite(p.Quality.Value)&&p.Quality is >=0 and <=1));
    }
    public Dictionary<string,PeerTelemetry> Read(string[] requested)
    {
        var value=Volatile.Read(ref response);
        if(DateTime.UtcNow-lastSeen>TimeSpan.FromSeconds(6)||!Valid(value,nonce,session,ids))return [];
        return value!.Peers.Where(p=>requested.Contains(p.SteamId,StringComparer.Ordinal)).ToDictionary(p=>p.SteamId);
    }
    public void Restart(){Stop();retryAfter=default;sdkChecked=default;Volatile.Write(ref status,"正在重新连接游戏");}
    public void Stop()
    {
        var previous=worker;var cancellation=lifetime;worker=null;lifetime=null;workerKey="";WorkerProcessId=null;
        Volatile.Write(ref response,null);lastSeen=default;
        if(previous==null)return;
        _=Task.Run(async()=>
        {
            try
            {
                cancellation?.Cancel();
                try{previous.StandardInput.Close();}catch(Exception ex)when(ex is IOException or InvalidOperationException or ObjectDisposedException){}
                using var deadline=new CancellationTokenSource(2000);
                try{await previous.WaitForExitAsync(deadline.Token);}catch(OperationCanceledException){if(!previous.HasExited)previous.Kill(entireProcessTree:false);}
            }
            catch(Exception ex)when(ex is InvalidOperationException or IOException or ObjectDisposedException or System.ComponentModel.Win32Exception){}
            finally{cancellation?.Cancel();cancellation?.Dispose();previous.Dispose();}
        });
    }
    public void Dispose()=>Stop();
}
