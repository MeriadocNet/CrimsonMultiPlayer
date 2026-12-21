using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CrimsonCoop.PanelApp;

internal static class Style
{
    internal static readonly Color Ground = Color.FromArgb(18, 23, 30);
    internal static readonly Color Surface = Color.FromArgb(28, 35, 44);
    internal static readonly Color Edge = Color.FromArgb(51, 62, 74);
    internal static readonly Color Ink = Color.FromArgb(243, 241, 234);
    internal static readonly Color Subtle = Color.FromArgb(166, 180, 195);
    internal static readonly Color Gold = Color.FromArgb(245, 195, 119);
    internal static readonly Color Jade = Color.FromArgb(115, 221, 192);
    internal static readonly Color Coral = Color.FromArgb(255, 145, 129);

    internal static Font Face(float size = 10, bool bold = false) =>
        new("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    internal static void Theme(Form form, string title, Size size)
    {
        form.AutoScaleDimensions = new SizeF(96, 96);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.Font = Face();
        form.Text = title;
        form.ShowIcon = false;
        form.BackColor = Ground;
        form.ForeColor = Ink;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.ClientSize = size;
        form.HandleCreated += (_, _) =>
        {
            int dark = 1;
            DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
        };
    }

    // Positive numbers are logical pixels. Zero splits the remaining space evenly.
    internal static TableLayoutPanel Rows(params (int Size, Control Item)[] cells) => Grid(true, cells);
    internal static TableLayoutPanel Cols(params (int Size, Control Item)[] cells) => Grid(false, cells);

    private static TableLayoutPanel Grid(bool rows, (int Size, Control Item)[] cells)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty,
            RowCount = rows ? cells.Length : 1, ColumnCount = rows ? 1 : cells.Length,
        };
        if (rows) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        else grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.SuspendLayout();
        for (int i = 0; i < cells.Length; i++)
        {
            var (size, control) = cells[i];
            var unit = size == 0 ? SizeType.Percent : SizeType.Absolute;
            if (rows) grid.RowStyles.Add(new RowStyle(unit, size == 0 ? 100 : size));
            else grid.ColumnStyles.Add(new ColumnStyle(unit, size == 0 ? 100 : size));
            control.TabIndex = i;
            grid.Controls.Add(control, rows ? 0 : i, rows ? i : 0);
        }
        grid.ResumeLayout(false);
        return grid;
    }

    internal static Label TextLabel(string text, Color? color = null, float size = 10,
        bool bold = false, ContentAlignment align = ContentAlignment.MiddleLeft) => new()
    {
        Text = text, ForeColor = color ?? Ink, Font = Face(size, bold), TextAlign = align,
        Dock = DockStyle.Fill, AutoEllipsis = true, Margin = Padding.Empty, UseMnemonic = false
    };

    internal static Button ActionButton(string text, bool primary = false)
    {
        var btn = new DarkButton
        {
            Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 0, 3), Font = Face(10, primary),
            ForeColor = primary ? Ground : Ink, BackColor = primary ? Gold : Edge,
            UseVisualStyleBackColor = false
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = primary ? Color.Wheat : Color.FromArgb(72, 86, 99);
        return btn;
    }

    private sealed class DarkButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            e.Graphics.Clear(Ground);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Subtle,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    internal static TextBox Entry(string label, int max) => new()
    {
        AccessibleName = label, MaxLength = max, BorderStyle = BorderStyle.None,
        Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty, BackColor = Ground, ForeColor = Ink
    };

    internal static Control Box(TextBox field)
    {
        var box = Rows((0, field));
        box.BackColor = Ground;
        box.Margin = new Padding(0, 3, 0, 3);
        box.Padding = new Padding(10, 0, 10, 0);
        box.Paint += (_, e) =>
        {
            using var pen = new Pen(field.Focused ? Gold : Edge);
            e.Graphics.DrawRectangle(pen, 0, 0, box.ClientSize.Width - 1, box.ClientSize.Height - 1);
        };
        field.GotFocus += (_, _) => box.Invalidate();
        field.LostFocus += (_, _) => box.Invalidate();
        box.MouseDown += (_, _) => field.Focus();
        return box;
    }
}

internal sealed partial class MainWindow
{
    private readonly TextBox address = Style.Entry("服务器域名或 IP 和端口", 259);
    private readonly TextBox name = Style.Entry("昵称", 20);
    private readonly TextBox note = Style.Entry("备注", 60);
    private readonly TextBox chat = Style.Entry("队伍消息", 120);
    private readonly Label status = Style.TextLabel("●  未连接大厅", Style.Subtle);
    private readonly Label hint = Style.TextLabel("", Style.Subtle, 9.5f);
    private readonly Label game = Style.TextLabel("", Style.Subtle, 9.5f, align: ContentAlignment.MiddleRight);
    private readonly Label team = Style.TextLabel("队伍   —", Style.Ink, 13, true);
    private readonly Label location = Style.TextLabel("", Style.Subtle, 9, align: ContentAlignment.MiddleRight);
    private readonly Label score = Style.TextLabel("集合得分   0", Style.Gold);
    private readonly Label objective = Style.TextLabel("", Style.Subtle, 9);
    private readonly Label saved = Style.TextLabel("已保存", Style.Ink, 11, true);
    private readonly Button compact = Style.ActionButton("精简雷达");
    private readonly Button sectionServer = Style.ActionButton("服务器");
    private readonly Button sectionTeam = Style.ActionButton("队伍与消息");
    private Control? serverPage;
    private Control? teamPage;
    private readonly Button checkWorld = Style.ActionButton("检查世界");
    private readonly Button connect = Style.ActionButton("连接大厅", true);
    private readonly Button enter = Style.ActionButton("加入游戏",true);
    private readonly Label entryHint = Style.TextLabel("",Style.Subtle,9.5f);
    private readonly Button save = Style.ActionButton("保存服务器");
    private readonly Button add = Style.ActionButton("新增");
    private readonly Button remove = Style.ActionButton("删除");
    private readonly Button rally = Style.ActionButton("集合   F9");
    private readonly Button send = Style.ActionButton("发送");
    private readonly ListBox favorites = new()
    {
        AccessibleName = "已保存的服务器，双击连接大厅",
        Dock = DockStyle.Fill, Margin = Padding.Empty, DrawMode = DrawMode.OwnerDrawFixed,
        BackColor = Style.Ground, ForeColor = Style.Ink, IntegralHeight = false, BorderStyle = BorderStyle.None
    };
    private readonly RichTextBox lines = new()
    {
        AccessibleName = "队伍消息记录", ReadOnly = true, BorderStyle = BorderStyle.None,
        ForeColor = Style.Ink, BackColor = Style.Ground, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6),
        DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical, TabStop = false
    };
    private readonly Radar radar = new();
    private readonly Roster roster = new();
    private Control teamArea = null!, worldArea = null!;
    private readonly Label worldAccess = Style.TextLabel("", Style.Gold, 11, true);
    private readonly Label worldScene = Style.TextLabel("", Style.Ink, 14, true);
    private readonly Label worldVitals = Style.TextLabel("", Style.Jade, 12);
    private readonly Label worldPosition = Style.TextLabel("", Style.Ink, 10);
    private readonly Label worldSample = Style.TextLabel("", Style.Subtle, 9);
    private readonly Label noServers = Style.TextLabel("保存地址和备注后，可从这里快速连接", Style.Subtle, 9,
        align: ContentAlignment.MiddleCenter);
    private readonly Label noMessages = Style.TextLabel("连接后可向全队发送消息", Style.Subtle, 9,
        align: ContentAlignment.MiddleCenter);

    private static Control WithHint(Control target, Label placeholder)
    {
        var area = new Panel { Dock = DockStyle.Fill, Margin = target.Margin, BackColor = Style.Ground };
        target.Margin = Padding.Empty;
        area.Controls.Add(target);
        area.Controls.Add(placeholder);
        target.Visible = false;
        placeholder.BringToFront();
        return area;
    }

    private void LayoutWindow()
    {
        SuspendLayout();
        Style.Theme(this, "红色沙漠  ·  多人联机", surface==null ? new Size(988,686) : new Size(448,704));
        AutoScroll = true;
        if (surface==null) MinimumSize = new Size(530,415);
        var logo = new Control { Dock = DockStyle.Fill, Margin = Padding.Empty };
        logo.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(logo.Width * .36f, logo.Height * .5f);
            g.ScaleTransform(logo.Width / 54f, logo.Width / 54f);
            using var p = new Pen(Style.Gold, 1.5f);
            using var fill = new SolidBrush(Style.Gold);
            g.DrawEllipse(p, -15, -15, 30, 30);
            g.FillPolygon(fill, new PointF[] { new(0,-22), new(8,8), new(0,3), new(-8,8) });
            g.DrawLine(p, 0, 9, 0, 21);
        };
        var details = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        teamArea = TeamSection();
        worldArea = WorldSection();
        worldArea.Visible = false;
        details.Controls.Add(teamArea);
        details.Controls.Add(worldArea);
        if (surface!=null)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar=false;
            StartPosition=FormStartPosition.Manual;
            Opacity=silentStart ? 0 : .95;
            compact.Text="收起  F8";
            var caption=Style.Cols((52,logo),(0,Style.Rows(
                (32,Style.TextLabel("多人联机",Style.Ink,14,true)),(0,status))),(92,compact));
            caption.Padding=new Padding(12,8,16,9);
            compact.Margin=new Padding(0,9,0,8);
            var tabs=Style.Cols((0,sectionServer),(0,sectionTeam));
            tabs.Padding=new Padding(16,0,16,4);
            sectionServer.Margin=new Padding(0,0,3,3);
            sectionTeam.Margin=new Padding(3,0,0,3);
            var pages=new Panel {Dock=DockStyle.Fill,Padding=new Padding(16,5,16,0),Margin=Padding.Empty};
            serverPage=ConnectionSection();
            teamPage=details;
            pages.Controls.Add(serverPage);
            pages.Controls.Add(teamPage);
            sectionServer.Click+=(_,_)=>{
                if(worldCheck!=null) EndInspection("已停止检查，未入场。");
                SelectPage(false);
            };
            sectionTeam.Click+=(_,_)=>SelectPage(true);
            var foot=Style.Cols((0,hint),(135,game));
            foot.Padding=new Padding(18,0,18,0);
            Controls.Add(Style.Rows((2,new Panel{BackColor=Style.Gold,Dock=DockStyle.Fill,Margin=Padding.Empty}),
                (74,caption),(45,tabs),(0,pages),(43,foot)));
            SelectPage(false);
            ResumeLayout(true);
            return;
        }
        var title = Style.Cols((54, logo), (190, Style.TextLabel("多人联机", Style.Ink, 17, true)),
            (0, status), (120, Style.TextLabel("F8   切换面板", Style.Subtle, 9.5f)), (96, compact));
        title.Padding = new Padding(22, 14, 22, 14);
        var settings = Style.Cols((374, ConnectionSection()), (0, details));
        settings.Padding = new Padding(16, 0, 16, 0);
        var bottom = Style.Cols((0, hint), (354, game));
        bottom.Padding = new Padding(21, 0, 21, 0);
        Controls.Add(Style.Rows((70, title), (0, settings), (48, bottom)));
        ResumeLayout(true);
    }

    private void SelectPage(bool showTeam)
    {
        if (serverPage==null || teamPage==null) return;
        serverPage.Visible=!showTeam;
        teamPage.Visible=showTeam;
        foreach(var tab in new[]{sectionServer,sectionTeam})
        {
            bool selected=(tab==sectionTeam)==showTeam;
            tab.BackColor=selected ? Color.FromArgb(55,49,41) : Style.Surface;
            tab.ForeColor=selected ? Style.Gold : Style.Subtle;
            tab.FlatAppearance.MouseOverBackColor=selected ? Color.FromArgb(72,61,46) : Style.Edge;
            tab.FlatAppearance.BorderColor=selected ? Color.FromArgb(128,100,61) : Style.Edge;
            tab.FlatAppearance.BorderSize=1;
        }
    }

    private Control ConnectionSection()
    {
        address.PlaceholderText = Bridge.DefaultServer;
        note.PlaceholderText = "选填";
        var nick = Style.Rows((30, Style.TextLabel("昵称", Style.Subtle)), (42, Style.Box(name)));
        nick.Margin = new Padding(0, 0, 6, 0);
        var memo = Style.Rows((30, Style.TextLabel("备注", Style.Subtle)), (42, Style.Box(note)));
        memo.Margin = new Padding(6, 0, 0, 0);
        var buttons = Style.Cols((surface==null?106:0, save), (surface==null?106:0, checkWorld), (0, connect));
        save.Margin = checkWorld.Margin = new Padding(0, 3, 8, 3);
        if (surface!=null)
        {
            connect.Font=Style.Face();
            connect.BackColor=Style.Edge;
            connect.ForeColor=Style.Ink;
            connect.FlatAppearance.MouseOverBackColor=Color.FromArgb(72,86,99);
            enter.Font=Style.Face(12,true);
            entryHint.TextAlign=ContentAlignment.MiddleCenter;
        }
        var actions = surface==null
            ? Style.Rows((46, buttons),(25, Style.TextLabel("检查世界会持续显示主机状态，不会入场。", Style.Subtle, 9)))
            : Style.Rows((51,enter),(30,entryHint),(40,buttons));
        actions.Padding = new Padding(0, 6, 0, 0);
        var controls = Style.Cols((0, saved), (64, add), (60, remove));
        controls.Margin = new Padding(0, 0, 0, 8);
        add.Margin = new Padding(0, 3, 6, 3);
        favorites.DrawItem += PaintFavorite;
        var left = Style.Rows(
            (surface==null?42:1, Style.TextLabel(surface==null?"服务器":"", Style.Ink, 13, true)),
            (27, Style.TextLabel("服务器地址  ·  域名或 IP:端口", Style.Subtle)), (42, Style.Box(address)),
            (78, Style.Cols((0, nick), (0, memo))),
            (surface==null?77:127, actions), (46, controls), (0, WithHint(favorites, noServers)),
            (29, Style.TextLabel("单击编辑，双击连接大厅", Style.Subtle, 9)));
        left.Margin = new Padding(0, 0, surface==null?12:0, 0);
        left.Padding = new Padding(20, 12, 20, 8);
        left.BackColor = Style.Surface;
        return left;
    }

    private Control WorldSection()
    {
        var header = Style.Cols((0, Style.TextLabel("服务端世界", Style.Ink, 13, true)),
            (168, Style.TextLabel("只读   ·   未入场", Style.Gold, 10, true, ContentAlignment.MiddleRight)));
        var host = Style.Rows(
            (42, Style.TextLabel("主机角色", Style.Subtle)), (60, worldScene),
            (48, worldVitals), (48, worldPosition), (0, worldSample));
        host.BackColor = Style.Ground;
        host.Padding = new Padding(20, 12, 20, 12);
        var view = Style.Rows((50, header), (66, worldAccess), (280, host),
            (0, Style.TextLabel("检查期间不会连接大厅、载入本地存档或控制主机角色。", Style.Subtle, 9)));
        view.BackColor = Style.Surface;
        view.Padding = new Padding(20, 10, 20, 20);
        return view;
    }

    private readonly ComboBox heroes=new(){ Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList };
    private readonly ComboBox destination=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly ComboBox recipient=new(){ Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList };
    private readonly Button inventory=Style.ActionButton("管理物品");
    private readonly Button grantItem=Style.ActionButton("添加物品");
    private readonly TextBox itemId=Style.Entry("物品 ID",9);
    private readonly TextBox quantity=Style.Entry("数量",3);
    private Control? inventoryPage;
    private Guid lastReceipt;
    private sealed record Target(int Id,string Name) { public override string ToString()=>Name; }
    private void RenderParty(Snapshot? state)
    {
        if(inventoryPage==null) return;
        var status=state?.Party;
        inventory.Visible=status?.Admin==true;
        heroes.Enabled=status!=null;
        if(status?.Admin!=true) inventoryPage.Visible=false;
        else if(inventoryPage.Visible && state!=null)
        {
            var targets=state.Members.Where(m=>m.Pilot.InWorld).Select(m=>new Target(m.Id,m.Name)).ToArray();
            if(!recipient.Items.Cast<Target>().SequenceEqual(targets))
            {
                var selected=recipient.SelectedItem as Target;
                recipient.Items.Clear();
                recipient.Items.AddRange(targets);
                if(selected!=null && targets.Contains(selected)) recipient.SelectedItem=selected;
            }
            grantItem.Enabled=status.InventoryAvailable && recipient.SelectedItem!=null;
            grantItem.Text=status.InventoryAvailable?"添加物品":"原生物品接口未连接";
        }
        if(status==null || status.Request==Guid.Empty || status.Request==lastReceipt) return;
        lastReceipt=status.Request;
        Notice(status.Result switch {
            "choice"=>"已同步选角偏好，游戏角色尚未切换。","switched"=>"角色已切换。",
            "duplicate"=>"该请求已处理。","unconfirmed"=>"无法核对物品到账，请勿重复发放。",
            "granted"=>"已确认物品发放。","busy"=>"操作过快。","unavailable"=>"原生物品接口未连接。",
            _=>"操作未执行，请检查权限和目标。"
        },status.Result is not ("switched" or "choice" or "granted"));
    }

    private Control PartyControls()
    {
        heroes.Items.AddRange(["角色偏好","克里夫","德米安","翁卡"]);
        heroes.SelectedIndex=0;
        heroes.SelectionChangeCommitted+=(_,_)=>{
            if(heroes.SelectedIndex>0) bridge.Request(new(Guid.NewGuid(),Character:heroes.SelectedIndex));
        };
        inventory.Visible=false;
        destination.Items.AddRange(["背包","个人仓库"]);
        destination.SelectedIndex=0;
        inventoryPage=Style.Rows((32,Style.TextLabel("管理员 · 发放物品",Style.Gold,11,true)),
            (38,Style.Cols((0,recipient),(120,destination))),(44,Style.Cols((0,Style.Box(itemId)),(84,Style.Box(quantity)))),(44,grantItem));
        inventoryPage.Visible=false;
        grantItem.Enabled=false;
        inventory.Click+=(_,_)=>{
            inventoryPage.Visible=!inventoryPage.Visible;
            inventory.Text=inventoryPage.Visible?"返回队伍":"管理物品";
        };
        grantItem.Click+=(_,_)=>{
            if(recipient.SelectedItem is not Target who || !int.TryParse(itemId.Text,out int item) || item<=0 ||
               !int.TryParse(quantity.Text,out int n) || n is <1 or >999)
                { Notice("请选择玩家并输入物品 ID 和数量（1–999）。",true); return; }
            if(!bridge.Request(new(Guid.NewGuid(),Target:who.Id,Item:item,Quantity:n,
                Destination:destination.SelectedIndex==1 ? ItemDestination.PersonalStorage : ItemDestination.Backpack)))
                Notice("请等待上一次操作完成。",true);
        };
        var body=new Panel{Dock=DockStyle.Fill};
        body.Controls.Add(roster);
        body.Controls.Add(inventoryPage);
        inventoryPage.BringToFront();
        return Style.Rows((38,Style.Cols((0,heroes),(110,inventory))),(0,body));
    }

    private Control TeamSection()
    {
        chat.PlaceholderText = "输入队伍消息，按 Enter 发送";
        send.Margin = new Padding(8, 3, 0, 3);
        roster.Margin = new Padding(12, 0, 0, 0);
        var mission = Style.Cols((0, Style.Rows((27, score), (27, objective))), (104, rally));
        mission.Padding = new Padding(0, 8, 0, 7);
        rally.Margin = new Padding(0, 7, 0, 7);
        var right = Style.Rows(
            (50, Style.Cols((142, team), (0, location))),
            (surface==null?234:200, surface==null ? Style.Cols((230, radar), (0, roster)) : PartyControls()),
            (69, mission),
            (34, Style.TextLabel("队伍消息", Style.Ink, 11, true)), (0, WithHint(lines, noMessages)),
            (42, Style.Cols((0, Style.Box(chat)), (84, send))));
        right.Padding = new Padding(20, 10, 20, 20);
        right.BackColor = Style.Surface;
        return right;
    }

    private void PaintFavorite(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || favorites.Items[e.Index] is not Favorite entry) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var brush = new SolidBrush(selected ? Style.Edge : Style.Ground);
        var bounds = e.Bounds;
        e.Graphics.FillRectangle(brush, bounds);
        bounds.Inflate(-LogicalToDeviceUnits(10), -LogicalToDeviceUnits(4));
        bounds.Height /= 2;
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, entry.Note.Length == 0 ? entry.Name : entry.Note,
            Font, bounds, selected ? Style.Gold : Style.Ink, flags);
        bounds.Offset(0, bounds.Height);
        TextRenderer.DrawText(e.Graphics, entry.Address, Font, bounds, Style.Subtle, flags);
    }
}
