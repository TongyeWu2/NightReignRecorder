using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using NightReignRecorder.Core;

namespace NightReignRecorder;

public sealed record OverlayPeer(string SteamId, string Name, PeerHistory History, PeerTelemetry? Telemetry, bool Blacklisted);

internal sealed class OverlayForm : Form
{
    IReadOnlyList<OverlayPeer> peers = [];
    string heading = "等待联机队友";
    int pending;
    bool clickThrough = true, rendering;
    double backgroundOpacity = .50;
    public event Action<Point>? PositionSaved;
    public bool LastPresentationSucceeded { get; private set; }
    public OverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false;
        BackColor = Color.Black; ForeColor = Color.White;
        DoubleBuffered = true; ClientSize = new Size(430, 170); Font = new Font("Microsoft YaHei UI", 9);
        StartPosition = FormStartPosition.Manual;
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x80000; if (clickThrough) p.ExStyle |= 0x20; return p; }
    }
    static bool HasCe(OverlayPeer peer) => peer.History.Local?.CeNote is { Length: > 0 } note && note != "未标注";
    int CardHeight(OverlayPeer peer) => 112 + BadgePainter.Height(Font, PeerPresentation.Compositions(peer.History), 386) + (HasCe(peer) ? 24 : 0);
    IEnumerable<(OverlayPeer Peer, Rectangle Bounds, int Index)> Cards()
    {
        int y = 42;
        for (int i = 0; i < peers.Count; i++)
        {
            var bounds = new Rectangle(10, y, 410, CardHeight(peers[i]));
            yield return (peers[i], bounds, i); y += bounds.Height + 8;
        }
    }
    public void SetClickThrough(bool value) { if (value == clickThrough) return; clickThrough = value; if (IsHandleCreated) RecreateHandle(); RenderNow(); }
    public void SetBackgroundOpacity(double value) { backgroundOpacity = Math.Clamp(value, .15, 1); RenderNow(); }
    public void UpdatePeers(IReadOnlyList<OverlayPeer> peers, string heading, int pending)
    {
        this.peers = peers; this.heading = heading; this.pending = pending;
        int cards = peers.Sum(p => CardHeight(p) + 8);
        ClientSize = new Size(430, peers.Count == 0 ? 170 : 42 + cards + 24); RenderNow();
    }
    static string Clean(string text) => text.Replace('\r', ' ').Replace('\n', ' ');
    public Bitmap RenderPreview()
    {
        var image = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height), PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(image); DrawContent(graphics); return image;
    }
    public void RenderNow()
    {
        if (rendering || !IsHandleCreated || !Visible || IsDisposed) return;
        rendering = true;
        try { using var image = RenderPreview(); LastPresentationSucceeded = LayeredOverlayPresenter.Present(Handle, Location, image); }
        finally { rendering = false; }
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (!IsDisposed) BeginInvoke((Action)RenderNow); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); RenderNow(); }
    protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); RenderNow(); }
    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Color.Transparent); }
    protected override void OnPaint(PaintEventArgs e) { DrawContent(e.Graphics); base.OnPaint(e); }
    void DrawContent(Graphics g)
    {
        g.Clear(Color.Transparent); g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.CompositingMode = CompositingMode.SourceCopy;
        using var background = new SolidBrush(Color.FromArgb((int)(backgroundOpacity * 210), 22, 31, 46)); g.FillRectangle(background, ClientRectangle);
        using var card = new SolidBrush(Color.FromArgb((int)(backgroundOpacity * 255), 32, 44, 62));
        foreach (var item in Cards()) g.FillRectangle(card, item.Bounds);
        g.CompositingMode = CompositingMode.SourceOver;
        using var title = new Font(Font.FontFamily, 11, FontStyle.Bold);
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        void Text(string text, Font font, Color color, Rectangle rect)
        {
            using var shadow = new SolidBrush(Color.FromArgb(230, 0, 0, 0)); using var brush = new SolidBrush(color);
            g.DrawString(Clean(text), font, shadow, new Rectangle(rect.X + 1, rect.Y + 1, rect.Width, rect.Height), format);
            g.DrawString(Clean(text), font, brush, rect, format);
        }
        Text(heading, title, Color.White, new(16, 8, 280, 28));
        Text(pending > 0 ? $"待评价 {pending} 局" : "黑夜君临", Font, Color.FromArgb(210, 224, 240), new(310, 10, 110, 24));
        if (peers.Count == 0) Text("进入联机后显示队友和历史评价", Font, Color.White, new(18, 64, 395, 35));
        foreach (var item in Cards())
        {
            var p = item.Peer; int y = item.Bounds.Y;
            using var stripe = new SolidBrush(item.Index == 0 ? Color.FromArgb(102, 171, 248) : Color.FromArgb(103, 209, 171));
            g.FillRectangle(stripe, 10, y, 4, item.Bounds.Height);
            bool community = PeerPresentation.CommunityMention(p.History);
            Text(p.Name, title, Color.White, new(22, y + 5, community ? 210 : 275, 27));
            if (community) BadgePainter.Draw(g, Font, ["《被挂》"], new(238, y + 8), 72);
            Text(p.Telemetry?.IsFriend == true ? "Steam 好友" : p.Telemetry?.IsFriend == false ? "非好友" : "好友未确认", Font,
                p.Telemetry?.IsFriend == true ? Color.FromArgb(129, 255, 185) : Color.FromArgb(215, 228, 241), new(315, y + 6, 100, 24));
            string ping = p.Telemetry?.PingMs is { } ms ? $"{ms:0} ms" : "延迟待同步";
            double? hours = p.Telemetry?.Hours ?? p.History.Local?.Hours;
            Text($"{PeerPresentation.EncounterText(p.History)}   {ping}   时长 {(hours.HasValue ? hours.Value.ToString("0.0") + " h" : "—")}   {(p.Blacklisted ? "已排除" : "")}",
                Font, Color.White, new(22, y + 33, 390, 24));
            using var wrapped = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
            g.DrawString(PeerPresentation.Evaluation(p.History), Font, Brushes.White, new Rectangle(22, y + 62, 386, 42), wrapped);
            var compositions = PeerPresentation.Compositions(p.History);
            if (compositions.Length > 0) BadgePainter.Draw(g, Font, compositions, new(22, y + 110), 386);
            if (HasCe(p)) Text("CE 手动备注：" + p.History.Local!.CeNote, Font, Color.White, new(22, item.Bounds.Bottom - 25, 386, 23));
        }
        Text(clickThrough ? "鼠标穿透已开启 · 在主窗口或托盘中解锁拖动" : "已解锁：拖动调整位置 · 双击队友打开主页", Font, Color.White, new(14, Height - 21, 410, 20));
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); if (clickThrough || e.Button != MouseButtons.Left) return;
        ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (!clickThrough)
        {
            var match = Cards().FirstOrDefault(c => c.Bounds.Contains(e.Location));
            if (match.Peer != null) Process.Start(new ProcessStartInfo(SteamIds.Url(match.Peer.SteamId)) { UseShellExecute = true });
        }
        base.OnMouseDoubleClick(e);
    }
    protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); PositionSaved?.Invoke(Location); }
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static bool GameIsForeground(int gamePid) { GetWindowThreadProcessId(GetForegroundWindow(), out uint pid); return gamePid > 0 && pid == gamePid; }
    public static IntPtr ForegroundWindow => GetForegroundWindow();
}
