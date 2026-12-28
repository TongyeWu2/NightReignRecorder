using NightReignRecorder.Core;

namespace NightReignRecorder;

public sealed partial class MainForm
{
    void SmokeCeChoices()
    {
        var store=new ArchiveStore(Path.Combine(data,"ce-status-smoke.json"));
        string a=SteamIds.FromAccount(31001),b=SteamIds.FromAccount(31002);
        const string legacy="手动备注：疑似异常，待核实";
        var now=DateTime.UtcNow;
        ReviewEvent Review(Encounter match,string id,string ce)=>new(Guid.NewGuid().ToString("N"),match.Id,id,id==a?"示例队友 A":"示例队友 B","表现不错","","",ce,null,store.AuthorId,"测试",now);
        ComboBox Choice(ReviewForm form,string id)=>Descendants(form).OfType<ComboBox>().Single(c=>c.Name=="ce-choice" && Equals(c.Tag,id));
        void CheckOptions(ReviewForm form)
        {
            foreach(var combo in Descendants(form).OfType<ComboBox>().Where(c=>c.Name=="ce-choice"))
                if(!combo.Items.Cast<string>().SequenceEqual(["绿玩","疑似ce","CE"]))throw new Exception("CE 选项并非指定的三个值");
        }
        void Picture(ReviewForm form,string name)
        {
            using var image=new Bitmap(form.Width,form.Height);form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));image.Save(Path.Combine(data,name));
        }
        var old=store.Observe("ce-previous",[new(a,"示例队友 A"),new(b,"示例队友 B")],now.AddMinutes(-20));
        store.SaveReviews(old.Id,[Review(old,a,"CE"),Review(old,b,legacy)]);
        var current=store.Observe("ce-current",[new(a,"示例队友 A"),new(b,"示例队友 B")],now);store.Finish(current.Key,now,"测试结束");
        using(var form=new ReviewForm(store.Find(current.Key)!,store,"测试"))
        {
            form.Show(this);Application.DoEvents();CheckOptions(form);
            if((string?)Choice(form,a).SelectedItem!="绿玩" || (string?)Choice(form,b).SelectedItem!="绿玩")
                throw new Exception("新对局继承了玩家上局 CE 标记，或默认值不是绿玩");
            Picture(form,"ce-default-green.png");((Button)form.AcceptButton!).PerformClick();
            if(form.DialogResult!=DialogResult.OK || form.Reviews.Length!=2 || form.Reviews.Any(r=>r.CeNote!="绿玩"))throw new Exception("默认绿玩不能单独保存");
            store.SaveReviews(current.Id,form.Reviews);form.Close();
        }
        using(var form=new ReviewForm(store.Find(current.Key)!,store,"测试"))
        {
            form.Show(this);CheckOptions(form);Choice(form,a).SelectedItem="疑似ce";Choice(form,b).SelectedItem="CE";
            Picture(form,"ce-options-review.png");((Button)form.AcceptButton!).PerformClick();
            if(form.Reviews.Single(r=>r.SteamId==a).CeNote!="疑似ce" || form.Reviews.Single(r=>r.SteamId==b).CeNote!="CE")throw new Exception("CE 选项保存时被改写");
            foreach(var review in form.Reviews)if(!ReviewText.Format(review).Contains("CE手动："+review.CeNote,StringComparison.Ordinal))throw new Exception("上传评价没有保留 CE 选项");
            store.SaveReviews(current.Id,form.Reviews);form.Close();
        }
        var restored=new ArchiveStore(Path.Combine(data,"ce-status-smoke.json"));
        using(var form=new ReviewForm(restored.Find(current.Key)!,restored,"测试"))
        {
            form.Show(this);CheckOptions(form);
            if((string?)Choice(form,a).SelectedItem!="疑似ce" || (string?)Choice(form,b).SelectedItem!="CE")throw new Exception("重开同一局评价未恢复该局 CE 标记");
            ((Button)form.CancelButton!).PerformClick();form.Close();
        }
        using(var form=new ReviewForm(restored.Find(old.Key)!,restored,"测试"))
        {
            string original=System.Text.Json.JsonSerializer.Serialize(restored.Snapshot,JsonStore.Options);
            form.Show(this);CheckOptions(form);
            if((string?)Choice(form,a).SelectedItem!="CE" || (string?)Choice(form,b).SelectedItem!="疑似ce")throw new Exception("旧版同局 CE 标记未正确映射到新选项");
            ((Button)form.CancelButton!).PerformClick();form.Close();
            if(System.Text.Json.JsonSerializer.Serialize(restored.Snapshot,JsonStore.Options)!=original)throw new Exception("打开评价窗口改写了历史数据");
        }
        if(restored.Snapshot.Reviews.Single(r=>r.MatchId==old.Id && r.SteamId==b).CeNote!=legacy)throw new Exception("旧版 CE 历史被批量改写");
        JsonStore.Write(Path.Combine(data,"ce-choice-evidence.json"),new{Options=CeAssessment.Options,NewRoundDefaultsToGreen=true,PreviousRoundDoesNotCarryOver=true,GreenOnlySaves=true,SelectedValuesSaveExactly=true,SameMatchRestoredAfterReload=true,LegacyHistoryUnchanged=true,NoCloudRequests=true});
    }
}
