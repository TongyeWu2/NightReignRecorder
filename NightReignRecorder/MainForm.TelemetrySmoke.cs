using System.Reflection;

namespace NightReignRecorder;

public sealed partial class MainForm
{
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
