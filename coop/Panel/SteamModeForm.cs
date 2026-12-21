using System.Text.Json;

namespace CrimsonCoop.PanelApp;

internal enum ProfileAction { Join, Retry, Discard }

internal sealed class SteamModeForm : Form
{
    private readonly Func<string, string, ProfileAction, Task<string?>> prepare;
    private readonly TextBox address = Style.Entry("服务器域名或 IP 和端口", 259);
    private readonly TextBox nickname = Style.Entry("昵称", 20);
    private readonly TextBox password = Style.Entry("8–64 位联机专用密码，勿使用 Steam 密码",64);
    internal string Password => password.Text;
    private readonly ComboBox saved = new()
    {
        AccessibleName = "已保存的服务器", DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat, DrawMode = DrawMode.OwnerDrawFixed,
        BackColor = Style.Ground, ForeColor = Style.Ink,
        Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty
    };
    private readonly CheckBox confirmed = new()
    {
        Text = "已确认无冲突，继续游戏",
        ForeColor = Style.Ink, Dock = DockStyle.Fill, Margin = Padding.Empty, Cursor = Cursors.Hand
    };
    internal bool ConfirmedMods => confirmed.Checked;
    private readonly CheckBox cloud = new()
    {
        Text = "已确认关闭 Steam 云同步",
        ForeColor = Style.Ink, Dock = DockStyle.Fill, Margin = Padding.Empty, Cursor = Cursors.Hand
    };
    private readonly Label countdown = Style.TextLabel("", Style.Gold, align: ContentAlignment.MiddleRight);
    private readonly Label message = Style.TextLabel("上次退出后未回传？请选择原服务器并填写原用户名补传。服务器换档后，可清空本机待同步进度再加入。", Style.Subtle, 9.5f);
    private readonly Button retry = Style.ActionButton("补传");
    private readonly Button discard = Style.ActionButton("清空当前待同步进度");
    private readonly Button solo = Style.ActionButton("单人游戏");
    private readonly Button join = Style.ActionButton("多人联机", true);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    private long deadline;
    private bool busy, selecting;

    internal SteamModeForm(Func<string, string, ProfileAction, Task<string?>> prepare)
        : this(prepare, new Favorites(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrimsonCoop"))) { }

    internal SteamModeForm(Func<string, string, ProfileAction, Task<string?>> prepare, Favorites favorites)
    {
        this.prepare = prepare;
        SuspendLayout();
        Style.Theme(this, "红色沙漠  ·  选择游戏模式", new Size(630, 560));
        MaximizeBox = MinimizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScroll = true;
        Padding = new Padding(24, 14, 24, 18);
        address.Text = Bridge.DefaultServer;
        nickname.Text = "User0";
        saved.Items.Add("手动填写");
        try
        {
            favorites.Load();
            saved.Items.AddRange(favorites.Entries);
            if (saved.Items.Count == 1) saved.Items[0] = "暂无收藏，可直接填写服务器";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            saved.Items[0] = "无法读取收藏，可直接填写服务器";
        }
        saved.SelectedIndex = 0;
        saved.DropDown += (_, _) => ResetIdle();
        saved.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool highlight = (e.State & (DrawItemState.Selected | DrawItemState.ComboBoxEdit)) == DrawItemState.Selected;
            using var background = new SolidBrush(highlight ? Style.Edge : Style.Ground);
            e.Graphics.FillRectangle(background, e.Bounds);
            var box = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(6), 0);
            TextRenderer.DrawText(e.Graphics, saved.Items[e.Index]?.ToString(), saved.Font, box, Style.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix);
        };
        saved.SelectedIndexChanged += (_, _) =>
        {
            if (saved.SelectedItem is Favorite item)
            {
                selecting = true;
                address.Text = item.Address;
                nickname.Text = item.Name;
                selecting = false;
            }
            ResetIdle();
        };
        password.UseSystemPasswordChar=true;
        password.TextChanged+=(_,_)=>ResetIdle();
        address.TextChanged += (_,_)=>password.Clear();
        nickname.TextChanged += (_,_)=>password.Clear();
        address.TextChanged += Edited;
        nickname.TextChanged += Edited;
        confirmed.CheckedChanged += (_, _) => ResetIdle();
        cloud.CheckedChanged += (_, _) => { join.Enabled = cloud.Checked && !busy; ResetIdle(); };
        join.Enabled = false;
        solo.Click += (_, _) => Finish(DialogResult.Cancel);
        join.Click += async (_, _) => await Submit(ProfileAction.Join);
        retry.Click += async (_, _) => await Submit(ProfileAction.Retry);
        discard.Click += async (_, _) => await Submit(ProfileAction.Discard);
        AcceptButton = CancelButton = solo;

        static Control Row(string title, Control field) =>
            Style.Cols((78, Style.TextLabel(title, Style.Subtle)), (0, field));
        var fields = Style.Rows((42, Row("收藏", saved)), (42, Row("服务器", Style.Box(address))),
            (42, Row("用户名", Style.Box(nickname))),
            (42, Row("密码", Style.Box(password))),
            (0, Style.TextLabel("首次登录自动注册并复制账号密码到剪贴板。旧角色请用原电脑和原用户名。", Style.Jade, 9.5f)));
        fields.Padding = new Padding(16, 8, 16, 6);
        fields.BackColor = Style.Surface;
        var heading = Style.Cols((0, Style.TextLabel("选择游戏模式", Style.Ink, 16, true)), (220, countdown));
        retry.Margin = new Padding(0, 3, 6, 3);
        discard.Margin = new Padding(6, 3, 0, 3);
        solo.Margin = new Padding(0, 3, 6, 3);
        join.Margin = Padding.Empty;
        var joinFrame = Style.Rows((0, join));
        joinFrame.BackColor = Style.Edge;
        joinFrame.Padding = new Padding(1);
        joinFrame.Margin = new Padding(6, 3, 0, 3);
        Controls.Add(Style.Rows((44, heading),
            (40, Style.TextLabel("加入时备份并临时切换存档，退出后恢复单人档并回传进度。右侧确认仅跳过 MOD 提示。", Style.Subtle,9.5f)),
            (226, fields), (42, Style.Cols((0, cloud), (0, confirmed))), (0, message),
            (46, Style.Cols((0, retry), (0, discard))),
            (54, Style.Cols((0, solo), (0, joinFrame)))));
        timer.Tick += (_, _) => TickIdle();
        ResumeLayout(true);
    }

    internal void Notice(string text) { message.Text=text; message.Refresh(); }
    private void Edited(object? sender, EventArgs e)
    {
        if (!selecting && saved.SelectedIndex != 0) saved.SelectedIndex = 0;
        ResetIdle();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        saved.ItemHeight = LogicalToDeviceUnits(29);
        AutoScrollMinSize = LogicalToDeviceUnits(new Size(562, 540));
        var area = Screen.FromControl(this).WorkingArea;
        if (Width > area.Width || Height > area.Height)
        {
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            CenterToScreen();
        }
        solo.Focus();
        ResetIdle();
        timer.Start();
    }

    private void ResetIdle()
    {
        if (busy) return;
        deadline = Environment.TickCount64 + 60_000;
        TickIdle();
    }

    private void TickIdle()
    {
        if (busy) return;
        long seconds = (deadline - Environment.TickCount64 + 999) / 1000;
        if (seconds <= 0) Finish(DialogResult.Cancel);
        else countdown.Text = $"{seconds} 秒后进入单人游戏";
    }

    private void Finish(DialogResult result)
    {
        if (busy) return;
        timer.Stop();
        DialogResult = result;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (busy) { e.Cancel = true; DialogResult = DialogResult.None; }
        else if (DialogResult != DialogResult.OK) DialogResult = DialogResult.Cancel;
    }

    private async Task Submit(ProfileAction action)
    {
        if (busy || (action == ProfileAction.Join && !cloud.Checked)) return;
        ResetIdle();
        string server = Bridge.Normalize(address.Text.Trim()) ?? "", name = nickname.Text.Trim();
        message.ForeColor = Style.Coral;
        if (!Bridge.ValidEndpoint(server) || server.StartsWith('['))
        {
            message.Text = "请填写域名或 IP 和端口，例如 127.0.0.1:31337。";
            address.Focus();
            return;
        }
        if (!Bridge.ValidName(name))
        {
            message.Text = "昵称可用 1–20 个汉字、字母、数字、下划线或短横线。";
            nickname.Focus();
            return;
        }
        if (action != ProfileAction.Discard && (password.Text.Length < 8 || password.Text.Any(char.IsControl)))
        {
            message.Text="请填写 8–64 位联机专用密码。";
            password.Focus();
            return;
        }
        timer.Stop();
        busy = true;
        confirmed.Enabled = password.Enabled = discard.Enabled = false;
        address.Enabled = nickname.Enabled = saved.Enabled = cloud.Enabled = solo.Enabled = join.Enabled = retry.Enabled = false;
        countdown.Text = "请稍候";
        message.ForeColor = Style.Gold;
        try
        {
            if (action == ProfileAction.Discard &&
                MessageBox.Show(this,
                    $"服务器  {server}\r\n用户名  {name}\r\n\r\n" +
                    "将先备份，再清空此角色在本机的待同步进度。未上传的进度将不再回传。\r\n" +
                    "单人档和服务器存档保持不变。下次加入时将从服务器重新获取存档。\r\n\r\n确认清空吗？",
                    "清空当前待同步进度", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            {
                message.ForeColor = Style.Subtle;
                message.Text = "已取消清空，待同步进度已保留。";
                return;
            }
            Notice(action switch
            {
                ProfileAction.Discard => "正在备份并清空本机待同步进度，请勿关闭游戏。",
                ProfileAction.Retry => "正在补传上次存档，请勿关闭游戏。",
                _ => "正在准备联机角色和独立存档，请稍候。"
            });
            string? error = await prepare(server, name, action);
            if (error == null && action == ProfileAction.Join)
            {
                busy = false;
                Finish(DialogResult.OK);
                return;
            }
            message.Text = error ?? (action == ProfileAction.Discard
                ? "已备份并清空本机待同步进度。点击「多人联机」从服务器重新获取存档。"
                : "补传成功。可以选择游戏模式了。");
            message.ForeColor = error == null ? Style.Jade : Style.Coral;
        }
        catch (Exception)
        {
            message.Text = action == ProfileAction.Discard
                ? "未能确认清空结果，请先核对进度，暂勿补传。"
                : "准备失败，请检查连接后重试。";
            message.ForeColor = Style.Coral;
        }
        finally
        {
            if (busy)
            {
                busy = false;
                if (action != ProfileAction.Discard) confirmed.Checked = false;
                confirmed.Enabled = password.Enabled = discard.Enabled = true;
                address.Enabled = nickname.Enabled = saved.Enabled = cloud.Enabled = solo.Enabled = retry.Enabled = true;
                join.Enabled = cloud.Checked;
                solo.Focus();
                ResetIdle();
                timer.Start();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}
