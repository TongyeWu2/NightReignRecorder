
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NightReignRecorder;

internal static class UiTheme
{
    public static readonly Color Background = Color.FromArgb(21,25,30), Surface = Color.FromArgb(29,35,43),
        Raised = Color.FromArgb(36,44,54), Border = Color.FromArgb(52,61,72), Text = Color.FromArgb(232,237,243),
        Muted = Color.FromArgb(164,175,189), Accent = Color.FromArgb(155,188,255), AccentInk = Color.FromArgb(20,36,63),
        Active = Color.FromArgb(41,59,87), Good = Color.FromArgb(142,200,171), Warning = Color.FromArgb(230,200,140), Danger = Color.FromArgb(226,165,162);
    public static readonly Font Body = new("Microsoft YaHei UI", 9.5f), Small = new("Microsoft YaHei UI", 8.5f),
        Caption = new("Microsoft YaHei UI", 8), Heading = new("Microsoft YaHei UI", 17, FontStyle.Bold),
        Subheading = new("Microsoft YaHei UI", 11, FontStyle.Bold), Name = new("Microsoft YaHei UI", 12, FontStyle.Bold);
    public static int Scale(Control c, int value) => (int)Math.Round(value * c.DeviceDpi / 96d);
    public static GraphicsPath Shape(Rectangle rect, int radius = 4)
    {
        var path = new GraphicsPath(); int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        if (d < 2) { path.AddRectangle(rect); return path; }
        path.AddArc(rect.X, rect.Y, d, d, 180, 90); path.AddArc(rect.Right-d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right-d, rect.Bottom-d, d, d, 0, 90); path.AddArc(rect.X, rect.Bottom-d, d, d, 90, 90); path.CloseFigure(); return path;
    }
    public static Label Label(string text, Font? font = null, Color? color = null) => new() {
        Text=text, Font=font??Body, ForeColor=color??Text, BackColor=Color.Transparent, AutoSize=true, Margin=new Padding(0,0,0,6)
    };
    public static SlateButton Button(string text, Action action, string icon="", bool primary=false, bool quiet=false)
    {
        var button = new SlateButton { Text=text, IconName=icon, Primary=primary, Quiet=quiet, AutoSize=true, Margin=new Padding(4,0,0,0) };
        button.Click += (_,_) => action(); return button;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox,object> comboStyles=new();
    public static void Apply(Control root)
    {
        Color prior=root.ForeColor;
        bool keepTone=root is Label && new[]{Text,Muted,Good,Warning,Danger,Accent}.Contains(prior);
        root.Font = root is Form ? Body : root.Font;
        if (root is not SlateButton and not PeerCard and not SlatePanel and not OverlayPreviewControl)
        {
            root.BackColor = root is Form ? Background : root.Parent?.BackColor ?? Background;
            root.ForeColor = keepTone?prior:Text;
        }
        if (root is DataGridView grid)
        {
            grid.BackgroundColor=Surface; grid.BorderStyle=BorderStyle.None; grid.GridColor=Border;
            grid.EnableHeadersVisualStyles=false; grid.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single;
            grid.ColumnHeadersDefaultCellStyle=new() { BackColor=Raised, ForeColor=Muted, Font=Small, SelectionBackColor=Raised, SelectionForeColor=Text };
            grid.DefaultCellStyle=new() { BackColor=Surface, ForeColor=Text, SelectionBackColor=Active, SelectionForeColor=Text, Font=Body, Padding=new Padding(8,7,8,7) };
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(26,32,39); grid.RowHeadersVisible=false;
            grid.ColumnHeadersHeight=40; grid.RowTemplate.Height=48; grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells;
            grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal; grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
        }
        else if (root is TextBox text) { text.BackColor=Background; text.ForeColor=Text; text.BorderStyle=BorderStyle.FixedSingle; if(!text.Multiline){text.AutoSize=false;text.Height=Math.Max(text.Height,Scale(text,30));} }
        else if (root is ComboBox combo) { combo.BackColor=Background; combo.ForeColor=Text; combo.FlatStyle=FlatStyle.Flat;
            if(!comboStyles.TryGetValue(combo,out _)){comboStyles.Add(combo,new object());combo.DrawMode=DrawMode.OwnerDrawFixed;combo.ItemHeight=Scale(combo,23);combo.DrawItem+=(_,e)=>{if(e.Index<0)return;using var brush=new SolidBrush(e.State.HasFlag(DrawItemState.Selected)?Active:Background);e.Graphics.FillRectangle(brush,e.Bounds);TextRenderer.DrawText(e.Graphics,combo.GetItemText(combo.Items[e.Index]),combo.Font,Rectangle.Inflate(e.Bounds,-4,0),combo.Enabled?Text:Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);e.DrawFocusRectangle();};}
        }
        else if (root is NumericUpDown number) { number.BackColor=Background; number.ForeColor=Text; number.BorderStyle=BorderStyle.FixedSingle; }
        else if (root is Button button && root is not SlateButton)
        {
            button.FlatStyle=FlatStyle.Flat; button.BackColor=Raised; button.ForeColor=Text; button.FlatAppearance.BorderColor=Border;
            button.FlatAppearance.MouseOverBackColor=Active; button.FlatAppearance.MouseDownBackColor=Background;
            button.Padding=new Padding(5,2,5,2); button.Font=Small; button.Cursor=Cursors.Hand; button.Height=Math.Max(button.Height,34);
        }
        else if (root is Label label) label.ForeColor=keepTone?prior:prior==Color.DimGray||prior==Color.Gray?Muted:Text;
        else if (root is LinkLabel link) { link.LinkColor=Accent; link.ActiveLinkColor=Text; link.VisitedLinkColor=Accent; }
        foreach (Control child in root.Controls) Apply(child);
        if (root is Form form)
        {
            form.AutoScaleMode=AutoScaleMode.Dpi;
            form.HandleCreated += (_,_) => DarkCaption(form);
            if (form.IsHandleCreated) DarkCaption(form);
        }
    }
    public static void DarkCaption(Form form)
    {
        try { int enabled=1; DwmSetWindowAttribute(form.Handle,20,ref enabled,sizeof(int)); } catch (DllNotFoundException) { }
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
}
