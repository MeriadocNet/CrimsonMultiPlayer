using System.Text.Json;
using CrimsonCoop;

namespace CrimsonCoop.PanelApp;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--steam-boot",var boot])
        {
            SteamBoot.Run(boot);
            return;
        }
        var surface=GameSurface.Parse(args);
        if(args.Length>2 && surface==null) return;
        if(surface!=null && Environment.GetEnvironmentVariable("CRIMSON_STEAM_MOD")=="1" &&
           Environment.GetEnvironmentVariable("CRIMSON_WORLD_ROLE")=="guest")
            ClientAccess.Grant=ReadGrant(surface.GamePid);
        using var backend = new Bridge(surface!=null ? args[..2] : args);
        using var window = new MainWindow(backend, DataDirectory(),surface);
        Application.Run(window);
    }

    internal static async Task<string?> ReadGrant(uint pid)
    {
        try
        {
            using var pipe=new System.IO.Pipes.NamedPipeClientStream(".","CrimsonGrant-"+pid,
                System.IO.Pipes.PipeDirection.In,System.IO.Pipes.PipeOptions.CurrentUserOnly|System.IO.Pipes.PipeOptions.Asynchronous);
            using var timeout=new CancellationTokenSource(10000);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var bytes=new byte[64];
            await pipe.ReadExactlyAsync(bytes,timeout.Token).ConfigureAwait(false);
            return System.Text.Encoding.ASCII.GetString(bytes);
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        { return null; }
    }
    private static string DataDirectory()
    {
        // Keep server favorites shared with the early MOD dialog. Player saves
        // and the game's per-character graphics settings stay in the profile.
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Environment.GetEnvironmentVariable("CRIMSON_STEAM_MOD")=="1" &&
            Environment.GetEnvironmentVariable("CRIMSON_WORLD_ROLE")=="guest")
        {
            var profile=new DirectoryInfo(local).Parent?.Parent;
            var players=profile?.Parent?.Parent;
            var home=players?.Parent?.Parent?.Parent;
            if (profile?.Name=="Profile" && players?.Name=="Players" && players.Parent?.Name=="ServerData" &&
                players.Parent.Parent?.Name=="Mod" && home?.Name=="CrimsonCoop") return home.FullName;
        }
        return Path.Combine(local,"CrimsonCoop");
    }
}

internal sealed partial class MainWindow : Form
{
    private readonly Bridge bridge;
    private readonly GameSurface? surface;
    private bool silentStart;
    private long lastToggle;
    protected override bool ShowWithoutActivation => silentStart;
    private readonly Favorites servers;
    private readonly MiniWindow mini = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 100 };
    private readonly ToolTip tooltips = new();
    private CancellationTokenSource? worldCheck;
    private HostView? worldView;
    private long receivedAt;
    private DateTime receivedLocal;
    private string? worldResult;
    private bool worldError;
    private long clearNoticeAt;
    private long lastLine = -1;
    private bool wasConnected;
    private bool choosing;
    private bool closed;
    private bool playerProfile;
    private bool automaticLobby;
    private string? entryMode;
    private long entrySentAt;

    internal MainWindow(Bridge backend, string dataDirectory, GameSurface? gameSurface=null)
    {
        bridge = backend;
        surface = gameSurface;
        silentStart = surface?.Quiet==true;
        servers = new Favorites(dataDirectory);
        LayoutWindow();
        address.Text = Bridge.DefaultServer;
        name.Text = "User0";
        tooltips.SetToolTip(compact, surface==null ? "切换到置顶雷达。按 F8 返回。" : "收起菜单，保留游戏右侧的玩家列表。");
        tooltips.SetToolTip(address, $"域名用 {Bridge.DefaultServer}，本机用 127.0.0.1:31337 或 [::1]:31337");
        tooltips.SetToolTip(enter,"连接大厅，世界就绪后自动创建或继续独立联机角色。");
        tooltips.SetToolTip(connect,"多人联机时连接大厅会自动入场。首次连接自动记录服务器证书。");
        tooltips.SetToolTip(name, "1–20 个汉字、英文字母、数字、下划线或短横线");
        tooltips.SetToolTip(radar, "白色箭头代表你，数字对应队员编号，金色菱形是集合点。");
        tooltips.SetToolTip(checkWorld, "持续查看服务端的角色信息。再次单击停止检查。不会进入大厅、启动游戏或读档。");
        tooltips.SetToolTip(rally, "以自己当前的位置发起集合，至少两人在 90 秒内到达 6 米范围得一分。");
        tooltips.SetToolTip(favorites, favorites.AccessibleName);
        favorites.SelectedIndexChanged += (_, _) => SelectServer();
        favorites.DoubleClick += (_, _) =>
        {
            if (favorites.IndexFromPoint(favorites.PointToClient(Cursor.Position)) >= 0)
            {
                SelectServer();
                Join();
            }
        };
        add.Click += (_, _) =>
        {
            favorites.ClearSelected();
            note.Clear();
            address.Clear();
            address.Focus();
        };
        remove.Click += (_, _) => RemoveServer();
        save.Click += (_, _) => SaveServer();
        checkWorld.Click += async (_, _) =>
        {
            if (worldCheck != null) EndInspection("已停止检查，未入场。");
            else await WatchWorldAsync();
        };
        address.TextChanged += (_, _) => EndInspection();
        name.TextChanged += (_, _) => EndInspection();
        connect.Click += (_, _) =>
        {
            clearNoticeAt = 0;
            if (bridge.Busy || bridge.Connected)
            {
                bridge.Disconnect();
            }
            else Join();
        };
        enter.Click += (_,_) => Join();
        send.Click += (_, _) => SendChat();
        rally.Click += (_, _) =>
        {
            if (!bridge.Rally()) Notice("暂时无法集合，请确认已经进场并完成定位。", true);
        };
        chat.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            SendChat();
        };
        address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Join();
        };
        compact.Click += (_, _) => ToggleView(forceMini: true);
        mini.Return += ShowMain;
        mini.Rally += () => bridge.Rally();
        refresh.Tick += (_, _) => Render();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        surface?.Attach(this);
        SetBoundsForDpi();
        try
        {
            servers.Load();
            Refill(Array.FindIndex(servers.Entries,e=>Bridge.SameServer(e.Address,Bridge.DefaultServer)));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Notice("读取 servers.json 失败。已保留原文件，可临时直连。", true);
        }
        bridge.Toggle += OnToggle;
        bridge.Exit += OnExit;
        var endpoint = Environment.GetEnvironmentVariable("CRIMSON_PLAYER_ADDRESS");
        var nickname = Environment.GetEnvironmentVariable("CRIMSON_PLAYER_NAME");
        if (endpoint != null && nickname != null && Bridge.ValidEndpoint(endpoint) && Bridge.ValidName(nickname))
        {
            playerProfile = true;
            favorites.SelectedIndex=Array.FindIndex(servers.Entries,e=>Bridge.SameServer(e.Address,endpoint));
            address.Text = endpoint;
            name.Text = nickname;
            if (favorites.SelectedIndex<0) note.Clear();
            automaticLobby=surface!=null;
            var mode=Environment.GetEnvironmentVariable("CRIMSON_JOIN_MODE");
            if (surface!=null && Environment.GetEnvironmentVariable("CRIMSON_WORLD_ROLE")=="guest" &&
                mode is "new" or "continue")
            {
                entryMode=mode;
                bridge.EnableAutomaticEntry();
            }
        }
        Render();
        refresh.Start();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (surface==null) return;
        if (silentStart)
        {
            Hide();
            silentStart=false;
            Opacity=.95;
        }
        else Activate();
    }

    private void SetBoundsForDpi()
    {
        AutoScrollMinSize = LogicalToDeviceUnits(surface==null ? new Size(910,653) : new Size(416,656));
        favorites.ItemHeight = Math.Clamp(LogicalToDeviceUnits(56), 1, 255);
        if (surface!=null) { surface.Position(this); return; }
        var area = Screen.FromControl(this).WorkingArea;
        if (Width > area.Width || Height > area.Height)
        {
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            CenterToScreen();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        SetBoundsForDpi();
    }

    private void SelectServer()
    {
        var favorite = favorites.SelectedItem as Favorite;
        remove.Enabled = favorite != null;
        save.Text = favorite == null ? "保存服务器" : "保存更改";
        if (favorite == null) return;
        address.Text = favorite.Address;
        note.Text = favorite.Note;
        name.Text = favorite.Name;
    }

    private void Refill(int selected)
    {
        favorites.Items.Clear();
        favorites.Items.AddRange(servers.Entries);
        favorites.SelectedIndex = selected;
        saved.Text = $"已保存   {servers.Entries.Length}";
        noServers.Visible = servers.Entries.Length == 0;
        favorites.Visible = servers.Entries.Length > 0;
        SelectServer();
    }

    private Favorite? Input()
    {
        if (Bridge.Normalize(address.Text.Trim()) is not {} endpoint)
        {
            Notice("请填写域名或 IP 和端口，例如 127.0.0.1:31337。", true);
            address.Focus();
            return null;
        }
        if (name.Text.Any(char.IsSurrogate) || !Bridge.ValidName(name.Text.Trim()))
        {
            Notice("昵称可用 1–20 个汉字、字母、数字、下划线或短横线。", true);
            name.Focus();
            return null;
        }
        if (note.Text.Any(char.IsControl) || char.IsHighSurrogate(note.Text.LastOrDefault()))
        {
            Notice("请检查备注中是否包含无效字符。", true);
            return null;
        }
        return new Favorite(endpoint, note.Text.Trim(), name.Text.Trim());
    }

    private void SaveServer()
    {
        if (Input() is not { } item) return;
        if (servers.Save(item, favorites.SelectedIndex) is { } problem) Notice(problem, true);
        else
        {
            Refill(0);
            Notice("已保存服务器地址、备注和昵称。");
        }
    }

    private void RemoveServer()
    {
        if (favorites.SelectedItem is not Favorite item) return;
        choosing = true;
        try
        {
            if (MessageBox.Show(this, $"从列表中删除 {item}？", "删除服务器",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            if (servers.Remove(favorites.SelectedIndex) is { } problem) Notice(problem, true);
            else
            {
                Refill(-1);
                Notice("服务器已从列表中移除。");
            }
        }
        finally { choosing = false; }
    }

    private void Join()
    {
        if (worldCheck != null || bridge.Busy || bridge.Connected || Input() is not { } entry) return;
        if (playerProfile &&
            (!Bridge.SameServer(entry.Address,Environment.GetEnvironmentVariable("CRIMSON_PLAYER_ADDRESS") ?? "") ||
             entry.Name!=Environment.GetEnvironmentVariable("CRIMSON_PLAYER_NAME")))
        {
            Notice("联机游戏已绑定本次启动地址与角色。更换时请退出后从启动器选择。",true);
            return;
        }
        worldResult = null;
        clearNoticeAt = 0;
        automaticLobby=false;
        bridge.Connect(entry.Address, entry.Name);
        Render();
    }

    private void RenderEntry(Snapshot? state,Pilot me,bool connected,bool busy,bool checking)
    {
        byte stage=bridge.Entry;
        if (bridge.EntrySent && entrySentAt==0)
        {
            entrySentAt=Environment.TickCount64;
            if (Visible && !choosing) surface!.ReturnToGame(this);
        }
        bool waiting=entrySentAt!=0 && stage is 0 or 1;
        bool lost=waiting && Environment.TickCount64-entrySentAt>3000;
        bool ready=state is { HostReady:true,HostState:"field_bound" };
        bool loading=stage is 2 or 3 or 4 || waiting && !lost;
        bool manual=stage is 5 or 6;
        bool failed=stage==7;
        bool inside=me.InWorld || stage==8;
        bool pending=entryMode!=null && connected && !inside && stage<=1 && entrySentAt==0;
        enter.Enabled=entryMode!=null && stage==1 && !inside && !busy &&
                      !checking && entrySentAt==0 && !connected;
        enter.Text=inside ? "已进入游戏" : failed ? "入场已停止" : busy ? "正在连接…" :
            pending && !ready ? "等待服务器世界" : loading || pending ? "正在进入…" :
            manual ? "请手动进入" : lost ? "等待确认" : "加入游戏";
        string action=entryMode=="new" ? "新建角色" : "继续游戏";
        entryHint.Text=entryMode==null
            ? "请在 Steam 启动时选择「多人联机」"
            : inside ? (bridge.SyncState==6 ? "角色状态已同步" : "已进场，等待角色同步")
            : busy ? "正在连接大厅，世界就绪后自动入场"
            : lost ? "尚未确认入场状态，请勿重复操作"
            : waiting ? "已提交入场请求，等待游戏确认"
            : pending && !ready ? "大厅已连接，世界就绪后自动入场"
            : stage switch {
                0 => "正在等待游戏插件就绪",
                2 => "正在确认主菜单按钮，请保持游戏在前台",
                3 => $"已请求{action}，请留意游戏提示",
                4 => "正在加载角色与场景，请稍候",
                5 => "请在游戏主菜单手动选择「新游戏」",
                6 => "请在游戏主菜单手动选择「继续」",
                7 => "联机存档或插件校验失败，请退出后重启",
                _ when pending => $"世界已就绪，正在请求{action}",
                _ => $"连接大厅后自动{action}"
            };
        entryHint.ForeColor=manual || failed ? Style.Coral : loading || pending || busy ? Style.Gold :
            inside && bridge.SyncState==6 ? Style.Jade : Style.Subtle;
        if (entryMode!=null && connected && !inside && (loading || manual || pending || failed))
        {
            status.Text=failed ? "●  已停止自动入场" : manual ? "●  等待手动入场" :
                pending && !ready ? "●  已连接大厅" : "●  正在进入游戏";
            status.ForeColor=manual || failed ? Style.Coral : Style.Gold;
        }
        if (entryMode!=null && loading) connect.Enabled=false;
    }

    private void EndInspection(string? reason = null, bool error = false)
    {
        var previous = worldCheck;
        worldCheck = null;
        worldView = null;
        receivedAt = 0;
        worldResult = reason;
        worldError = error;
        if (previous == null) return;
        previous.Cancel();
        if (!closed && !IsDisposed) Render();
    }

    private async Task WatchWorldAsync()
    {
        if (worldCheck != null || bridge.Busy || bridge.Connected || Input() is not { } entry) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = request.Token;
        worldCheck = request;
        worldResult = null;
        clearNoticeAt = 0;
        Render();
        void Receive(HostView next)
        {
            long stamp = Environment.TickCount64;
            var received = DateTime.Now;
            Post(() =>
            {
                // A cancelled worker can still have a final update waiting on the UI queue.
                if (worldCheck != request || token.IsCancellationRequested) return;
                if (receivedAt == 0) request.CancelAfter(Timeout.Infinite); // WatchAsync monitors heartbeats.
                receivedAt = stamp;
                receivedLocal = received;
                worldView = next;
                Render();
            });
        }
        try
        {
            var reason = await Task.Run(() => Bridge.InspectWorldAsync(entry.Address, entry.Name,
                Receive, token), token).WaitAsync(token);
            if (worldCheck == request) EndInspection(reason);
        }
        catch (Exception ex)
        {
            if (worldCheck != request) return;
            EndInspection(ex switch
            {
                OperationCanceledException => "世界检查超时，请检查服务器地址和端口。",
                SessionError error => error.Message,
                _ => "无法完成世界检查，请检查服务器状态。"
            }, true);
        }
    }

    private void RenderInspection(bool checking)
    {
        // Never use lobby state, the local campaign or the last good pilot as a fallback.
        if (worldView != null && Environment.TickCount64 - receivedAt >= 3500) worldView = null;
        var host = worldView?.Host;
        worldAccess.Text = !checking ? "" : worldView != null ? WorldSession.Explain(worldView.Access)
            : receivedAt == 0 ? "正在验证服务器并获取世界状态…" : "等待服务端更新…";
        worldScene.Text = host != null ? $"场景 {host.Scene}" + (worldView!.Access == "paused" ? "   ·   暂停" : "")
            : checking ? "暂无主机角色数据" : "";
        worldVitals.Text = host is { HasVitals: true } ? $"生命值   {host.Hp:0.###} / {host.MaxHp:0.###}" : "";
        worldPosition.Text = host is { HasPosition: true }
            ? $"X  {host.X:0.0}      Y  {host.Y:0.0}      Z  {host.Z:0.0}" : "";
        worldSample.Text = host == null ? "" : $"主机版本 {worldView!.Build}    ·    采样 {worldView.Tick}";
        if (checking)
        {
            game.Text = worldView == null ? "等待主机状态" : $"收到更新   {receivedLocal:HH:mm:ss}";
            hint.Text = "点击“停止检查”返回。修改地址或昵称也会停止检查。";
            hint.ForeColor = Style.Subtle;
        }
        teamArea.Visible = !checking;
        worldArea.Visible = checking;
    }

    private void SendChat()
    {
        if (chat.Text.Trim() is not { Length: > 0 } message) return;
        if (!bridge.Chat(message)) Notice("消息未发送，请检查连接后重试。", true);
        else chat.Clear();
        chat.Focus();
    }

    private void Notice(string message, bool error = false)
    {
        clearNoticeAt = Environment.TickCount64 + 5000;
        hint.Text = message;
        hint.ForeColor = error ? Style.Coral : Style.Jade;
    }

    private void Render()
    {
        if (surface!=null && !choosing && !closed)
        {
            if (!surface.Alive) { Close(); return; }
            if (Visible && !silentStart && (!surface.Position(this) || !surface.InFront(this))) Hide();
        }
        var connected = bridge.Connected;
        var busy = bridge.Busy;
        var state = connected ? bridge.State : null;
        RenderParty(state);
        var me = bridge.Local;
        bool checking = worldCheck != null;
        bool idle = !checking && !busy && !connected;
        bool steamTitle=entryMode!=null && surface?.Quiet==true && bridge.Entry==1 &&
            Environment.GetEnvironmentVariable("CRIMSON_STEAM_MOD")=="1";
        if (automaticLobby && idle && !choosing && (me.InWorld || me.HasPosition || steamTitle))
        {
            automaticLobby=false;
            Join();
            return;
        }
        if (wasConnected && !connected)
        {
            lines.Clear();
            chat.Clear();
            lastLine = -1;
            if (mini.Visible) ShowMain();
        }
        if (connected && !wasConnected && surface!=null && Visible && !choosing &&
            (entryMode==null || me.InWorld))
            surface.ReturnToGame(this);
        if (!connected && wasConnected && surface!=null) SelectPage(false);
        wasConnected = connected;
        status.Text = connected ? playerProfile ? "●   大厅已连接   ·   独立角色存档" : "●   大厅已连接"
            : checking ? "●   实时世界检查   ·   未入场"
            : busy ? "●   正在连接大厅" : "●   未连接大厅";
        status.ForeColor = connected ? Style.Jade : busy || checking ? Style.Gold : Style.Subtle;
        if(surface!=null)
        {
            if (connected)
                status.Text=state==null ? "正在等待服务器更新" : "●  已连接    ·    "+Bridge.Describe(bridge.SyncState);
            bool wasChecking=sectionServer.Text=="停止检查";
            sectionServer.Text=checking ? "停止检查" : "服务器";
            sectionTeam.Text=checking ? "世界状态" : "队伍与消息";
            sectionTeam.Enabled=!checking;
            if (checking!=wasChecking) SelectPage(checking);
        }
        checkWorld.Enabled = idle || checking;
        checkWorld.Text = checking ? "停止检查" : "检查世界";
        compact.Enabled = connect.Enabled = save.Enabled = !checking;
        connect.Text = connected ? "离开大厅" : busy ? "取消连接" : "连接大厅";
        if (surface!=null) RenderEntry(state,me,connected,busy,checking);
        address.ReadOnly = name.ReadOnly = busy || connected;
        add.Enabled = favorites.Enabled = idle;
        remove.Enabled = idle && favorites.SelectedItem != null;
        chat.ReadOnly = !connected;
        send.Enabled = connected;
        rally.Visible = state?.Party==null;
        rally.Enabled = rally.Visible && connected && me.InWorld && me.HasPosition && !me.Paused && state?.Rally == null;
        RenderInspection(checking);
        if (checking) return;
        game.Text = me.InWorld
            ? (playerProfile ? "联机存档   ·   " : "本地存档   ·   ") + (me.Paused ? "已暂停" : me.HasPosition ? "已进场" : "已进场，定位中")
            : bridge.GameStatus;
        if (surface!=null && state!=null)
        {
            var self=state.Members.Single(m=>m.Id==state.Self);
            game.Text=$"{self.Name}    ·    "+(self.PingMs is int ms ? $"{ms} ms" : "测量中");
        }
        if (idle && worldResult != null && Environment.TickCount64 >= clearNoticeAt)
        {
            hint.Text = $"世界检查   ·   {worldResult}";
            hint.ForeColor = worldError ? Style.Coral : Style.Gold;
        }
        else if (Environment.TickCount64 >= clearNoticeAt)
        {
            var message = bridge.Status;
            hint.Text = message switch
            {
                "未连接" or "已断开" when playerProfile => "角色同步由游戏联机 MOD 处理。大厅提供聊天和集合，退出游戏后请等待存档回传。",
                "已连接" when playerProfile => "角色存档在正常退出后回传到启动时选择的服务器。联机状态请查看游戏内提示。",
                "未连接" => "大厅提供聊天和集合。使用联机启动器可加载服务端保存的个人进度。",
                "已连接" => "各自使用本地存档，可聊天、集合和查看队友投影。战斗与任务进度不共享。",
                _ => message
            };
            if(surface!=null) hint.Text = message switch {
                "已连接" when state?.SyncedGuests is int synced => $"已同步 {synced} 人    ·    F9 集合    ·    F8 收起",
                "已连接" => "F9 集合    ·    F8 收起菜单",
                "未连接" or "已断开" => "F8 打开或收起菜单",
                _ => message
            };
            hint.ForeColor = idle && message is not ("未连接" or "已断开") ? Style.Coral : Style.Subtle;
        }
        team.Text = state == null ? "队伍   —" : $"队伍   {state.Members.Length} / {state.Capacity}";
        location.Text = me.InWorld && me.HasPosition
            ? $"本地场景 {me.Scene}\nX {me.X:0.0}   Y {me.Y:0.0}   Z {me.Z:0.0}" : "暂无本地坐标";
        score.Text = state?.Party!=null ? "地图探索" : state == null ? "队伍集合" :
            $"集合得分   {state.Score}     ·     " + (state.HostReady && state.HostState=="field_bound" ? "世界已加载" : state.HostState switch
            {
                "off" => "仅大厅，无世界",
                "no_user" or "no_actor" => "世界尚未加载",
                "starting" => "世界加载中",
                "waiting" => "等待世界状态",
                "closing" => "世界关闭中",
                "exited" => "世界已关闭",
                _ => "世界状态未确认"
            });
        objective.Text = state?.Party!=null ? "多人探索 · 任务触发受限" : Map.Objective(state, me);
        if (mini.Visible) mini.UpdateMap(state, me);
        else if (Visible)
        {
            if(surface==null) radar.UpdateMap(state, me);
            roster.UpdateList(bridge.ForRoster(state), me,bridge.HostPing);
        }
        foreach (var line in state?.Lines ?? [])
        {
            if (line.Id <= lastLine) continue;
            lastLine = line.Id;
            if (lines.TextLength > 24000)
            {
                lines.Select(0, lines.Text.IndexOf('\n', 8000) + 1);
                lines.SelectedText = "";
            }
            lines.SelectionStart = lines.TextLength;
            lines.SelectionColor = Style.Gold;
            lines.AppendText(line.Name + "   ");
            lines.SelectionColor = Style.Ink;
            lines.AppendText(line.Text + "\n");
            lines.ScrollToCaret();
        }
        noMessages.Visible = lines.TextLength == 0;
        lines.Visible = lines.TextLength != 0;
        noMessages.Text = connected ? "还没有队伍消息，按 Enter 发送" : "连接后可向全队发送消息";
    }

    private void OnToggle() => Post(() => ToggleView());
    private void OnExit() => Post(Close);
    private void Post(Action action)
    {
        try { BeginInvoke(() => { if (!closed) action(); }); }
        catch (InvalidOperationException) { /* window already closed */ }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F9) { rally.PerformClick(); return true; }
        if (keyData != Keys.F8 && !(surface!=null && keyData==Keys.Escape)) return base.ProcessCmdKey(ref msg, keyData);
        ToggleView();
        return true;
    }

    private void ToggleView(bool forceMini = false)
    {
        if (choosing) return;
        if (surface!=null)
        {
            if (Environment.TickCount64-lastToggle<250) return;
            lastToggle=Environment.TickCount64;
            if (Visible) surface.ReturnToGame(this);
            else if (surface.Position(this))
            {
                SelectPage(worldCheck!=null || bridge.Connected && (entryMode==null || bridge.Local.InWorld));
                ShowMain();
            }
            return;
        }
        if (mini.Visible || !Visible || WindowState == FormWindowState.Minimized) ShowMain();
        else if (worldCheck != null) WindowState = FormWindowState.Minimized;
        else
        {
            // A normal standalone launch always keeps a reachable taskbar window.
            if (bridge.Connected || !bridge.Attached || forceMini)
            {
                mini.UpdateMap(bridge.State, bridge.Local);
                mini.Show();
            }
            Hide();
        }
    }

    private void ShowMain()
    {
        mini.Hide();
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        closed = true;
        EndInspection();
        refresh.Dispose();
        tooltips.Dispose();
        bridge.Toggle -= OnToggle;
        bridge.Exit -= OnExit;
        mini.Dispose();
        base.OnFormClosed(e);
    }
}

internal sealed class MiniWindow : Form
{
    private readonly Radar radar = new();
    private readonly Label detail = Style.TextLabel("", Style.Subtle, 9);
    internal event Action? Return;
    internal event Action? Rally;
    protected override bool ShowWithoutActivation => true;

    internal MiniWindow()
    {
        SuspendLayout();
        Style.Theme(this, "队伍雷达", new Size(286, 326));
        TopMost = true;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Opacity = .94;
        var back = Style.ActionButton("主面板");
        back.Click += (_, _) => Return?.Invoke();
        var footer = Style.Cols((0, detail), (76, back));
        footer.Padding = new Padding(9, 3, 8, 4);
        Controls.Add(Style.Rows((0, radar), (44, footer)));
        ResumeLayout(true);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        Location = new Point(area.Right - Width - 18, area.Top + 18);
    }

    internal void UpdateMap(Snapshot? state, Pilot me)
    {
        radar.UpdateMap(state, me);
        var near = state?.VisibleMembers.Where(m => m.Id != state.Self && Map.Visible(me, m.Pilot))
            .Min(m => (float?)Map.Distance(me, m.Pilot.X, m.Pilot.Y, m.Pilot.Z));
        detail.Text = state?.Rally != null ? Map.Objective(state, me)
            : near != null ? $"最近队友   {near:0.0} 米" : "等待同场景队友";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Return?.Invoke();
        }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F9) { Rally?.Invoke(); return true; }
        if (keyData != Keys.F8) return base.ProcessCmdKey(ref msg, keyData);
        Return?.Invoke();
        return true;
    }
}
