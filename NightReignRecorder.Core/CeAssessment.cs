namespace NightReignRecorder.Core;

/// <summary>Manual assessment choices. Normalizing an editor value never rewrites stored history.</summary>
public static class CeAssessment
{
    public const string Normal = "绿玩", Suspected = "疑似ce", Confirmed = "CE";
    public static string[] Options => [Normal, Suspected, Confirmed];
    public static bool IsOption(string? value) => value is Normal or Suspected or Confirmed;
    public static string EditorValue(string? sameMatchValue) => sameMatchValue switch
    {
        Suspected or "疑似CE" or "手动备注：疑似异常，待核实" => Suspected,
        Confirmed => Confirmed,
        _ => Normal
    };
}
