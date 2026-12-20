
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using NightReignRecorder.Core;

namespace NightReignRecorder;

public sealed record OverlayPeer(string SteamId,string Name,PeerHistory History,PeerTelemetry? Telemetry,bool Blacklisted,SteamGameProfile? Profile=null,string RoundState="");

internal sealed class OverlayForm : Form
{
    IReadOnlyList<OverlayPeer> peers=[];
    string heading="等待联机队友";
    int pending;
    bool clickThrough=true,rendering;
    double backgroundOpacity=.50;
    public event Action<Point>? PositionSaved;
    public bool LastPresentationSucceeded { get; private set; }
    public OverlayForm()
    {
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;BackColor=Color.Black;ForeColor=UiTheme.Text;
        DoubleBuffered=true;ClientSize=new(430,170);Font=new Font("Microsoft YaHei UI",9);StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.Dpi;
    }
    int S(int v)=>UiTheme.Scale(this,v);
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams
    {
        get {var p=base.CreateParams;p.ExStyle|=0x08000000|0x80|0x8|0x80000;if(clickThrough)p.ExStyle|=0x20;return p;}
    }
    static bool HasCe(OverlayPeer peer)=>peer.History.Local?.CeNote is {Length:>0} note&&note!="未标注";
    static string[] Labels(OverlayPeer p)=>[..PeerPresentation.Compositions(p.History),..p.Profile?.AccessLabels??[],..p.Profile?.AwardLabels??[],..p.Blacklisted?new[]{"已排除"}:[],..p.RoundState=="skipped"?new[]{"已跳过本局"}:p.RoundState=="reviewed"?new[]{"本局已保存"}:[]];
    int CardHeight(OverlayPeer peer)=>S(111)+BadgePainter.Height(Font,Labels(peer),S(386),DeviceDpi)+(HasCe(peer)?S(24):0);
    IEnumerable<(OverlayPeer Peer,Rectangle Bounds,int Index)> Cards()
    {
        int y=S(42);
        for(int i=0;i<peers.Count;i++){var bounds=new Rectangle(S(10),y,S(410),CardHeight(peers[i]));yield return(peers[i],bounds,i);y+=bounds.Height+S(8);}
    }
    public void SetClickThrough(bool value){if(value==clickThrough)return;clickThrough=value;if(IsHandleCreated)RecreateHandle();RenderNow();}
    public void SetBackgroundOpacity(double value){backgroundOpacity=Math.Clamp(value,.15,1);RenderNow();}
    public void UpdatePeers(IReadOnlyList<OverlayPeer> peers,string heading,int pending)
    {
        this.peers=peers;this.heading=heading;this.pending=pending;
        int cards=peers.Sum(p=>CardHeight(p)+S(8));ClientSize=new(S(430),peers.Count==0?S(170):S(42)+cards+S(24));RenderNow();
    }
    public Bitmap RenderPreview()
    {
        var image=new Bitmap(Math.Max(1,ClientSize.Width),Math.Max(1,ClientSize.Height),PixelFormat.Format32bppPArgb);
        image.SetResolution(DeviceDpi,DeviceDpi);using var graphics=Graphics.FromImage(image);DrawContent(graphics);return image;
    }
    public void RenderNow()
    {
        if(rendering||!IsHandleCreated||!Visible||IsDisposed)return;rendering=true;
        try{using var image=RenderPreview();LastPresentationSucceeded=LayeredOverlayPresenter.Present(Handle,Location,image);}
        finally{rendering=false;}
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);if(!IsDisposed)BeginInvoke((Action)RenderNow);}
    protected override void OnShown(EventArgs e){base.OnShown(e);RenderNow();}
    protected override void OnLocationChanged(EventArgs e){base.OnLocationChanged(e);RenderNow();}
    protected override void OnDpiChanged(DpiChangedEventArgs e){base.OnDpiChanged(e);UpdatePeers(peers,heading,pending);}
    protected override void OnPaintBackground(PaintEventArgs e)=>e.Graphics.Clear(Color.Transparent);
    protected override void OnPaint(PaintEventArgs e){DrawContent(e.Graphics);base.OnPaint(e);}
    void DrawContent(Graphics g)
    {
        g.Clear(Color.Transparent);g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;g.SmoothingMode=SmoothingMode.AntiAlias;
        g.CompositingMode=CompositingMode.SourceCopy;
        using(var background=new SolidBrush(Color.FromArgb((int)(backgroundOpacity*210),UiTheme.Background)))g.FillRectangle(background,ClientRectangle);
        using(var card=new SolidBrush(Color.FromArgb((int)(backgroundOpacity*255),UiTheme.Surface)))
            foreach(var item in Cards())g.FillRectangle(card,item.Bounds);
        g.CompositingMode=CompositingMode.SourceOver;
        using var title=new Font(Font.FontFamily,11,FontStyle.Bold);
        using var format=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap,LineAlignment=StringAlignment.Center};
        void Text(string text,Font font,Color color,Rectangle rect)
        {
            string clean=text.Replace('\r',' ').Replace('\n',' ');
            using var shadow=new SolidBrush(Color.FromArgb(215,0,0,0));using var ink=new SolidBrush(color);
            g.DrawString(clean,font,shadow,new Rectangle(rect.X+S(1),rect.Y+S(1),rect.Width,rect.Height),format);
            g.DrawString(clean,font,ink,rect,format);
        }
        Text(heading,title,UiTheme.Text,new(S(16),S(8),S(280),S(28)));
        Text(pending>0?$"待评价 {pending} 局":"黑夜君临",Font,UiTheme.Muted,new(S(310),S(10),S(110),S(24)));
        if(peers.Count==0)Text("进入联机后显示队友和历史评价",Font,UiTheme.Text,new(S(18),S(64),S(395),S(35)));
        foreach(var item in Cards())
        {
            var p=item.Peer;int y=item.Bounds.Y;using var stripe=new SolidBrush(item.Index==0?UiTheme.Accent:UiTheme.Good);
            g.FillRectangle(stripe,S(10),y,S(3),item.Bounds.Height);
            bool community=PeerPresentation.CommunityMention(p.History);
            Text(p.Name,title,UiTheme.Text,new(S(22),y+S(5),S(community?210:275),S(27)));
            if(community)BadgePainter.Draw(g,Font,["《被挂》"],new(S(238),y+S(8)),S(72),DeviceDpi);
            Text(p.Telemetry?.IsFriend==true?"Steam 好友":p.Telemetry?.IsFriend==false?"非好友":"好友未确认",Font,
                p.Telemetry?.IsFriend==true?UiTheme.Good:UiTheme.Muted,new(S(315),y+S(6),S(100),S(24)));
            string ping=p.Telemetry?.PingMs is {} ms?$"{(p.Telemetry.Source.Contains("估算")?"~":"")}{ms:0} ms":"延迟待同步";
            var durationInfo=PeerHoursPresentation.Resolve(p.Profile,p.Telemetry?.Hours,p.History.Local?.Hours);
            string duration=durationInfo.Text+(durationInfo.Source=="历史记录"?"（历史）":"");
            Text($"{PeerPresentation.EncounterText(p.History)}   {ping}   {duration}",Font,UiTheme.Text,new(S(22),y+S(33),S(390),S(24)));
            using var wrap=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.LineLimit};
            using var textBrush=new SolidBrush(UiTheme.Text);
            g.DrawString(PeerPresentation.Evaluation(p.History),Font,textBrush,new Rectangle(S(22),y+S(63),S(386),S(39)),wrap);
            var labels=Labels(p);if(labels.Length>0)BadgePainter.Draw(g,Font,labels,new(S(22),y+S(108)),S(386),DeviceDpi);
            if(HasCe(p))Text("CE 手动备注："+p.History.Local!.CeNote,Font,UiTheme.Muted,new(S(22),item.Bounds.Bottom-S(25),S(386),S(23)));
        }
        Text(clickThrough?"鼠标穿透已开启 · 在主窗口或托盘中解锁拖动":"已解锁：拖动调整位置 · 双击队友打开主页",Font,UiTheme.Muted,new(S(14),Height-S(21),S(410),S(20)));
    }
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(clickThrough||e.Button!=MouseButtons.Left)return;ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);}
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if(!clickThrough){var match=Cards().FirstOrDefault(c=>c.Bounds.Contains(e.Location));if(match.Peer!=null)Process.Start(new ProcessStartInfo(SteamIds.Url(match.Peer.SteamId)){UseShellExecute=true});}
        base.OnMouseDoubleClick(e);
    }
    protected override void OnResizeEnd(EventArgs e){base.OnResizeEnd(e);PositionSaved?.Invoke(Location);}
    [DllImport("user32.dll")]static extern bool ReleaseCapture();
    [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    public static bool GameIsForeground(int gamePid){GetWindowThreadProcessId(GetForegroundWindow(),out uint pid);return gamePid>0&&pid==gamePid;}
    public static IntPtr ForegroundWindow=>GetForegroundWindow();
}
