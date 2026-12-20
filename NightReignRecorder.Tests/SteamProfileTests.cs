
using System.Net;
using System.Text;
using NightReignRecorder.Core;

public static class SteamProfileTests
{
    static readonly string Id=SteamIds.FromAccount(10001),Other=SteamIds.FromAccount(10002);
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static string Profile(string detail="1,830 hrs on record Currently In-Game",string? comments=null,bool wrong=false)
        => "<html><!-- responsive_page_legacy_content --><head><script src=\"profile.js\"></script><script>g_rgProfileData = {\"steamid\":\""+(wrong?Other:Id)+"\",\"personaname\":\"示例\"};</script></head><body><span class=\"actual_persona_name\">示例</span><div class=\"profile_content\"><div class=\"profile_leftcol\"><div class=\"recent_game\"><a href=\"https://store.steampowered.com/app/1245620/\">other</a><div class=\"game_info_details\">9,999 hrs on record</div></div><div class=\"recent_game\"><a href=\"https://store.steampowered.com/app/2622380/\">NIGHTREIGN</a><div class=\"game_info_details\">"+detail+"</div></div>"+(comments??"<div class=\"profile_comment_area\"><div id=\"commentthread_Profile_"+Id+"_area\"></div><script>InitializeCommentThread();</script></div>")+"</div><div class=\"profile_rightcol\"></div></div></body></html>";
    static string Awards() => "<div class=\"profile_small_header_text\"><a href=\""+SteamIds.Url(Id)+"\">示例</a></div><div class=\"profile_awards_header_title\">获得的奖励<div>收到的奖励总数：13</div></div><div class=\"profile_awards_section\">"
        + Award(19,"小丑",3)+Award(28,"欢乐有趣",10)+"</div><div class=\"profile_awards_header_title\">送出的奖励</div><div class=\"profile_awards_section\">"+Award(19,"小丑",999)+Award(28,"欢乐有趣",888)+"</div>";
    static string Award(int id,string name,int count)=>"<div class=\"profile_award available\"><img class=\"profile_award_icon\" alt=\""+name+"\" src=\"https://store.steamstatic.com/public/images/loyalty/reactions/still/"+id+".png?v=5\"><div class=\"profile_award_name\">"+name+" (x"+count+")</div></div>";
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var publicProfile=SteamGameProfiles.ParseProfile(Id,Profile());
        Check(publicProfile.Hours==1830&&publicProfile.HoursStatus==SteamHoursStatus.Available,"Wrong app or comma-formatted hours");
        Check(publicProfile.Comments==SteamCommentsStatus.Open,"Logged-out viewer incorrectly classified as closed comments");
        var decimalHours=SteamGameProfiles.ParseProfile(Id,Profile("302.7 hrs on record last played on Dec 19"));
        Check(decimalHours.Hours==302.7,"Decimal hours incorrect");
        var privateHours=SteamGameProfiles.ParseProfile(Id,Profile("Currently In-Game"));
        Check(privateHours.Hours==null&&privateHours.HoursStatus==SteamHoursStatus.Private&&privateHours.HoursLabel=="私密资料","Hidden hours became zero or wrong label");
        var closed=SteamGameProfiles.ParseProfile(Id,Profile(comments:""));
        Check(closed.Comments==SteamCommentsStatus.Closed&&closed.Hours==1830,"Closed comments erased readable playtime");
        Check(closed.AccessLabels.SequenceEqual(["关闭评论区"]),"Closed comments label missing");
        var emptyComments=SteamGameProfiles.ParseProfile(Id,Profile(comments:"<div class=\"profile_comment_area\">  </div>"));
        Check(emptyComments.Comments==SteamCommentsStatus.Closed&&emptyComments.Hours==1830,"Actual Steam empty comment container not detected");
        string privateHtml="<script>g_rgProfileData = {\"steamid\":\""+Id+"\",\"personaname\":\"示例\"};</script><div class=\"profile_private_info\">This profile is private.</div>";
        var hidden=SteamGameProfiles.ParseProfile(Id,privateHtml);
        Check(hidden.Visibility==SteamProfileVisibility.Private&&hidden.HoursLabel=="私密资料"&&hidden.Comments==SteamCommentsStatus.Unknown,"Private profile confused with comments disabled");
        Check(PeerHoursPresentation.Resolve(hidden,99,88).Value==null,"Private profile exposed cached hours");
        Check(PeerHoursPresentation.Resolve(publicProfile with{Hours=null,HoursStatus=SteamHoursStatus.NotListed},12.3).Source=="P2P 自动读取","P2P hours lost when Steam game is not listed");
        Check(PeerHoursPresentation.Resolve(null,null,88).Source=="历史记录"&&!PeerHoursPresentation.Resolve(null,null,88).Automatic,"Historical hours mislabeled as automatic");
        bool rejected=false;try{SteamGameProfiles.ParseProfile(Id,Profile(wrong:true));}catch(InvalidDataException){rejected=true;}
        Check(rejected,"Mismatched Steam identity accepted");
        rejected=false;try{SteamGameProfiles.ParseProfile(Id,"<title>Steam Community :: Sign In</title>");}catch(InvalidDataException){rejected=true;}
        Check(rejected,"Login page interpreted as private profile");
        var awards=SteamGameProfiles.ParseAwards(Id,Awards());
        Check(awards.Jester==3&&awards.Funny==10,"Awards Given mixed into Awards Received");
        var display=publicProfile with{JesterCount=awards.Jester,FunnyCount=awards.Funny};
        Check(display.AwardLabels.SequenceEqual(["小丑 ×3","欢乐有趣 ×10"]),"Positive award labels incorrect");
        Check((display with{JesterCount=0,FunnyCount=null}).AwardLabels.Length==0,"Empty award counts displayed");
        var handler=new Handler();using(var client=new SteamGameProfiles(handler))
        {
            var first=await client.Read(Id);var again=await client.Read(Id);
            Check(first.Hours==1830&&first.JesterCount==3&&first.FunnyCount==10&&handler.Count==2&&again==first,"Public HTTP query or cache failed");
        }
        var redirect=new Handler{ExternalRedirect=true};using(var client=new SteamGameProfiles(redirect))
        {var result=await client.Read(Id);Check(result.Hours==null&&result.HoursStatus==SteamHoursStatus.Unavailable&&redirect.Count==1,"External redirect followed");}
        File.WriteAllText(Path.Combine(directory,"results.txt"),"PASS: correct AppID/hours, privacy, independent comments, identity, awards received/given, optional labels, public HTTP cache and redirect boundaries.");
    }
    sealed class Handler:HttpMessageHandler
    {
        public int Count;public bool ExternalRedirect;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Count++;Check(request.Method==HttpMethod.Get&&request.RequestUri!.Host=="steamcommunity.com","Unexpected request");
            Check(!request.Headers.Contains("Cookie")&&!request.Headers.Contains("Authorization"),"Private credential used");
            if(ExternalRedirect)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found){Headers={Location=new Uri("https://example.invalid/")}});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(request.RequestUri!.AbsolutePath.Contains("/awards")?Awards():Profile(),Encoding.UTF8,"text/html")});
        }
    }
}
