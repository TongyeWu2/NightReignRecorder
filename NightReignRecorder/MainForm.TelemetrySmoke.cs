using System.Reflection;

namespace NightReignRecorder;

public sealed partial class MainForm
{
    static void SmokeBuiltinProtocol()
    {
        string a=NightReignRecorder.Core.SteamIds.FromAccount(111), b=NightReignRecorder.Core.SteamIds.FromAccount(222);
        var peer=new NightReignRecorder.Core.PeerTelemetry(a,45,Source:"内置 P2P · 链路估算",ReadUtc:DateTime.UtcNow,IsFriend:true);
        var message=new BuiltinP2PResponse(1,"request","session",[peer],"内置已连接",true,true,1,1,1,1);
        if(!BuiltinP2PMonitor.Valid(message,"request","session",[a]))throw new Exception("内置延迟有效响应被拒绝");
        foreach(var invalid in new[]{message with{Nonce="other"},message with{SessionKey="old"},message with{Peers=[peer with{SteamId=b}]},
            message with{Peers=[peer with{PingMs=double.NaN}]},message with{Peers=[peer with{PingMs=10001}]},
            message with{Peers=[peer with{Source=null!}]},message with{Peers=[null!]},message with{Peers=[peer,peer]}})
            if(BuiltinP2PMonitor.Valid(invalid,"request","session",[a]))throw new Exception("内置延迟无效响应未隔离");
    }

    static void SmokeTelemetryParsing()
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var normalize = typeof(P2PTelemetryAdapter).GetMethod("NormalizeSteamId", flags)!;
        var number = typeof(P2PTelemetryAdapter).GetMethod("Number", flags)!;
        string? Id(string value) => (string?)normalize.Invoke(null, [value]);
        double? Value(string value, double max, bool integer) => (double?)number.Invoke(null, [value, max, integer]);
        if (Id("[U:1:123]") != "76561197960265851" || Id("76561197960265851") != "76561197960265851"
            || Id("[U:1:0]") != null || Id("76561197960265851junk") != null)
            throw new Exception("P2P SteamID 列识别测试失败");
        if (Value("123", 10000, true) != 123 || Value("1,234", 10000, true) != 1234
            || Value("205,8h", 999999, false) != 205.8 || Value("0.95", 1, false) != .95
            || Value("--", 10000, true) != null || Value("Private", 999999, false) != null
            || Value("10001", 10000, true) != null || Value("1.01", 1, false) != null)
            throw new Exception("P2P 延迟、时长与连接质量解析测试失败");
    }
}
