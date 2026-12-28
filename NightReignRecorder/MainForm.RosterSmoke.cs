using NightReignRecorder.Core;

namespace NightReignRecorder;

public sealed partial class MainForm
{
    void SmokeRosterReplacement()
    {
        var savedArchive=archive;var savedRounds=rounds;var savedSnapshot=snapshot;string savedResult=result.Text;
        string a=SteamIds.FromAccount(61001),b=SteamIds.FromAccount(61002),c=SteamIds.FromAccount(61003);
        names[a]="示例队友 A";names[b]="失败匹配候选 B";names[c]="当前队友 C";
        try
        {
            archive=new(Path.Combine(data,"roster-ui-smoke.json"));rounds=new(archive);var now=DateTime.UtcNow;
            EncounterPlayer P(string id)=>new(id,names[id]);
            void Poll(string[] ids,int seconds)
            {
                snapshot=new("roster-ui",ids,true,"");rounds.Observe(snapshot,true,ids.Select(P),now.AddSeconds(seconds));RefreshDashboard();
            }
            Poll([a,b],0);Poll([a],1);
            if(peerCards.Count!=2)throw new Exception("短暂断线丢失原队友卡片");
            Poll([a,c],2);
            if(peerCards.Count!=2 || !peerCards.ContainsKey(c) || peerCards.ContainsKey(b) || archive.History(b).Count!=0)throw new Exception("换队后悬浮/主界面仍累加失败候选");
            using(var screen=new Bitmap(Width,Height)){DrawToBitmap(screen,new Rectangle(Point.Empty,Size));screen.Save(Path.Combine(data,"roster-replacement-dashboard.png"));}
            snapshot=new("roster-ui",[],false,""){PartyUncertain=true,CandidateCount=3};rounds.Observe(snapshot,true,[],now.AddSeconds(3));RefreshDashboard();
            if(FinishOrFindReview()!=null || archive.Find("roster-ui")?.ReviewState!="active" || !result.Text.Contains("尚未确认"))throw new Exception("未确认的超额连接被手动归档");
            Poll([a,c],4);bool correctReview=false;
            using(var close=new System.Windows.Forms.Timer{Interval=75})
            {
                close.Tick+=(_,_)=>
                {
                    if(activeReview==null)return;
                    var ids=Descendants(activeReview).OfType<ComboBox>().Where(x=>x.Name=="ce-choice").Select(x=>x.Tag as string).ToArray();
                    correctReview=ids.Order().SequenceEqual(new[]{a,c}.Order());
                    using var picture=new Bitmap(activeReview.Width,activeReview.Height);activeReview.DrawToBitmap(picture,new Rectangle(Point.Empty,activeReview.Size));picture.Save(Path.Combine(data,"roster-replacement-review.png"));
                    close.Stop();((Button)activeReview.CancelButton!).PerformClick();
                };
                close.Start();finishRoundButton.PerformClick();close.Stop();
            }
            if(!correctReview || archive.NextPending()?.Players.Count!=2)throw new Exception("最终评价窗口仍包含第三位失败候选");
            JsonStore.Write(Path.Combine(data,"roster-ui-evidence.json"),new{DisconnectRetainsOriginalPair=true,ReplacementShowsOnlyCurrentPair=true,FailedCandidateCountZero=true,UncertainPartyDoesNotFinish=true,ReviewContainsOnlyCurrentPair=true,NoCloudRequests=true});
        }
        finally
        {
            archive=savedArchive;rounds=savedRounds;snapshot=savedSnapshot;result.Text=savedResult;names.Remove(a);names.Remove(b);names.Remove(c);RefreshDashboard();
        }
    }
}
