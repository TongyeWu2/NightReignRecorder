
using System.Globalization;

namespace NightReignRecorder.Core;

public sealed record PeerHoursInfo(double? Value,string Text,string Source,bool Automatic);
public static class PeerHoursPresentation
{
    public static PeerHoursInfo Resolve(SteamGameProfile? profile,double? p2pHours,double? historicalHours=null)
    {
        if(profile?.Visibility==SteamProfileVisibility.Private||profile?.HoursStatus==SteamHoursStatus.Private)
            return new(null,"私密资料","私密资料",false);
        if(profile?.HoursStatus==SteamHoursStatus.Available&&profile.Hours is {} steam)
            return new(steam,Format(steam),"Steam 自动读取",true);
        if(p2pHours is {} p2p)return new(p2p,Format(p2p),"P2P 自动读取",true);
        if(historicalHours is {} old)return new(old,Format(old),"历史记录",false);
        return new(null,profile?.HoursStatus==SteamHoursStatus.Unavailable?"读取失败":"暂未获取",
            profile?.HoursStatus==SteamHoursStatus.Unavailable?"稍后自动重试":"Steam 公开资料",false);
    }
    static string Format(double hours)=>hours.ToString("N1",CultureInfo.CurrentCulture)+" h";
}
