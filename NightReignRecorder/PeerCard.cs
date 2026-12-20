
using System.Drawing.Drawing2D;
using NightReignRecorder.Core;

namespace NightReignRecorder;

internal sealed class PeerCard : SlatePanel
{
    readonly SlateButton review,exclude,more,profileLink;
    readonly ToolTip hints=new() { AutoPopDelay=15000 };
    public OverlayPeer Peer { get; private set; }
    public event Action<string>? ReviewRequested, ExcludeRequested, DetailsRequested, ProfileRequested;
    public PeerCard(OverlayPeer peer)
    {
        Peer=peer;Margin=new Padding(0,0,0,12);Padding=new Padding(0);MinimumSize=new(270,180);AccessibleRole=AccessibleRole.Grouping;
        review=UiTheme.Button("写评价",()=>ReviewRequested?.Invoke(Peer.SteamId),"message-square");review.AutoSize=false;
        exclude=UiTheme.Button("",()=>ExcludeRequested?.Invoke(Peer.SteamId),"ban",quiet:true);exclude.AutoSize=false;
        more=UiTheme.Button("",()=>DetailsRequested?.Invoke(Peer.SteamId),"menu",quiet:true);more.AutoSize=false;
        profileLink=UiTheme.Button("Steam 主页",()=>ProfileRequested?.Invoke(Peer.SteamId),"arrow-up-right",quiet:true);profileLink.AutoSize=false;profileLink.Font=UiTheme.Caption;
        Controls.AddRange([review,exclude,more,profileLink]);hints.SetToolTip(exclude,"加入本地排除名单");hints.SetToolTip(more,"SteamID、主页与资料来源");
        DoubleClick+=(_,_)=>ProfileRequested?.Invoke(Peer.SteamId);Cursor=Cursors.Default;
        Resize+=(_,_)=>LayoutCard();LayoutCard();
    }
    string[] Labels() => [.. PeerPresentation.Compositions(Peer.History), .. Peer.Profile?.AccessLabels??[], .. Peer.Profile?.AwardLabels??[],
        .. Peer.Blacklisted?new[]{"已排除"}:[],..Peer.RoundState=="skipped"?new[]{"已跳过本局"}:Peer.RoundState=="reviewed"?new[]{"本局已保存"}:[]];
    int S(int x)=>UiTheme.Scale(this,x);
    public void SetPeer(OverlayPeer peer)
    {
        Peer=peer;review.Enabled=!peer.Blacklisted&&peer.RoundState is not ("skipped" or "reviewed");exclude.Enabled=!peer.Blacklisted;AccessibleName=peer.Name+"，"+PeerPresentation.EncounterText(peer.History);LayoutCard();
        hints.SetToolTip(this,peer.Name+"\nSteamID64："+peer.SteamId+"\n"+PeerPresentation.Evaluation(peer.History)+"\n"+(peer.Profile?.Comments==SteamCommentsStatus.Closed?"评论状态依据 Steam 公开页面可见性判断。\n":"")+(peer.Profile?.Note??"Steam 公开资料仅在可读取时显示")+"\n双击打开 Steam 主页");
        Invalidate();
    }
    void LayoutCard()
    {
        int tagHeight=BadgePainter.Height(UiTheme.Caption,Labels(),Math.Max(50,Width-S(36)),DeviceDpi);
        int height=S(190)+tagHeight;if(Height!=height)Height=height;
        more.Bounds=new(Width-S(46),S(13),S(30),S(30));
        int historyWidth=TextRenderer.MeasureText(PeerPresentation.EncounterText(Peer.History),UiTheme.Caption,Size.Empty,TextFormatFlags.NoPadding).Width;
        profileLink.Visible=Width>S(490);profileLink.Bounds=new(Math.Min(S(69)+historyWidth+S(9),Width-S(150)),S(43),S(103),S(25));
        review.Bounds=new(Width-S(107),Height-S(47),S(89),S(32));
        exclude.Bounds=new(Width-S(145),Height-S(47),S(31),S(32));
    }
    protected override void OnDpiChangedAfterParent(EventArgs e){base.OnDpiChangedAfterParent(e);LayoutCard();}
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        int pad=S(18),avatar=S(39);
        using(var shape=UiTheme.Shape(new Rectangle(pad,S(18),avatar,avatar),S(4)))
        {using var fill=new SolidBrush(UiTheme.Active);g.FillPath(fill,shape);using var pen=new Pen(Color.FromArgb(64,82,109));g.DrawPath(pen,shape);}
        string initial=Peer.Name.Length>0?System.Globalization.StringInfo.GetNextTextElement(Peer.Name):"?";
        TextRenderer.DrawText(g,initial,UiTheme.Name,new Rectangle(pad,S(18),avatar,avatar),UiTheme.Accent,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        int reserved=50+(Peer.Telemetry?.IsFriend==true?92:0)+(PeerPresentation.CommunityMention(Peer.History)?68:0);
        int left=pad+avatar+S(12),nameWidth=Math.Max(S(45),Width-left-S(reserved));
        TextRenderer.DrawText(g,Peer.Name,UiTheme.Name,new Rectangle(left,S(16),nameWidth,S(25)),UiTheme.Text,TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter);
        int actual=Math.Min(nameWidth,TextRenderer.MeasureText(Peer.Name,UiTheme.Name,Size.Empty,TextFormatFlags.NoPadding).Width);
        int badgeX=left+actual+S(10);
        if(Peer.Telemetry?.IsFriend==true&&badgeX+S(88)<Width-S(49))
        {UiIcons.Draw(g,"user-round-check",new(badgeX,S(24),S(12),S(12)),UiTheme.Good);TextRenderer.DrawText(g,"Steam 好友",UiTheme.Caption,new Rectangle(badgeX+S(17),S(20),S(80),S(23)),UiTheme.Good,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);badgeX+=S(92);}
        if(PeerPresentation.CommunityMention(Peer.History)&&badgeX+S(60)<Width-S(42))
            BadgePainter.Draw(g,UiTheme.Caption,["《被挂》"],new(badgeX,S(20)),S(65),DeviceDpi);
        TextRenderer.DrawText(g,PeerPresentation.EncounterText(Peer.History),UiTheme.Caption,new Rectangle(left,S(46),profileLink.Visible?Math.Max(S(90),profileLink.Left-left-S(5)):Width-left-S(50),S(22)),UiTheme.Muted,TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g,PeerPresentation.Evaluation(Peer.History),UiTheme.Body,new Rectangle(pad,S(79),Width-S(36),S(39)),UiTheme.Text,TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
        var labels=Labels();BadgePainter.Draw(g,UiTheme.Caption,labels,new(pad,S(127)),Width-S(36),DeviceDpi);
        int line=Height-S(63);using(var pen=new Pen(UiTheme.Border))g.DrawLine(pen,pad,line,Width-pad,line);
        Metric(g,pad,line+S(9),"signal",Peer.Telemetry?.Source.Contains("估算")==true?"延迟 · 估算":"当前延迟",Peer.Telemetry?.PingMs is {} ping?$"{ping:0} ms":"等待同步",
            Peer.Telemetry?.PingMs.HasValue==true?Peer.Telemetry.Source:"当前尚未测得",false);
        var profile=Peer.Profile;
        var resolved=PeerHoursPresentation.Resolve(profile,Peer.Telemetry?.Hours,Peer.History.Local?.Hours);
        string hours=resolved.Text,source=resolved.Source;
        Metric(g,pad+S(117),line+S(9),"clock-3","黑夜君临时长",hours,source,true);
    }
    void Metric(Graphics g,int x,int y,string icon,string label,string value,string source,bool hours)
    {
        UiIcons.Draw(g,icon,new(x,y,S(12),S(12)),UiTheme.Muted);
        TextRenderer.DrawText(g,label,UiTheme.Caption,new Rectangle(x+S(17),y-S(2),S(140),S(17)),UiTheme.Muted,TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g,value,UiTheme.Body,new Rectangle(x,y+S(15),hours?S(155):S(108),S(22)),UiTheme.Text,TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
        if(Width>S(580))TextRenderer.DrawText(g,source,UiTheme.Caption,new Rectangle(x+(hours?S(165):S(0)),y+S(19),hours?S(145):0,S(18)),(source.Contains("私密")?UiTheme.Muted:source.Contains("重试")?UiTheme.Warning:source.Contains("自动")?UiTheme.Good:UiTheme.Muted),TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
    }
    protected override void Dispose(bool disposing){if(disposing)hints.Dispose();base.Dispose(disposing);}
}
