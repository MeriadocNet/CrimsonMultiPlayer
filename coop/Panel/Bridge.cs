using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Threading.Channels;

namespace CrimsonCoop.PanelApp;

// The game creates a local pipe, starts the panel, and accepts only its child PID.
internal sealed class Bridge : IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? connection;
    private Channel<(string? Message, bool Mark)>? queue;
    // Publish each pair of pipe reads as one sample. A late second read must
    // never combine a new local scene with the previous peer's confirmation.
    internal sealed record GameSample(Pilot Local, LinkSample Link, long At, byte Entry = 0,byte? HeroRecord=null,bool FocusActive=false,byte ActiveHero=0);
    internal sealed class ServerSample(Snapshot value, long at)
    {
        // Do not retain a hidden pilot even if a server sent one by mistake.
        // Camp stock belongs to the native game resource list only. The
        // separate CampReplica consumes it before publishing UI state.
        public Snapshot Value { get; } = value.Camp!=null || value is { HideHost:true, Host:not null }
            ? value with { Host=value.HideHost ? null : value.Host, Camp=null } : value;
        public long At { get; } = at;
    }
    private volatile ServerSample? state;
    private volatile GameSample? sample;
    // Only the launcher-bound guest overlay opts in. Cancellation closes
    // this gate until a new lobby connection, even if a final snapshot races it.
    private volatile bool automaticEntry;
    private const int Cancelled = -1, Pending = 0, Sent = 1;
    private int entryCommand;
    private const int LinkLifetime = 1500; // WorldLink.h, in milliseconds
    private const int ServerLifetime = 1800;
    private volatile string status = "未连接", game = "独立面板 · 未连接游戏";
    private volatile bool attached, busy;
    public bool Attached => attached;
    public string GameStatus => game;
    public string Status => status;
    public bool Connected => state != null;
    internal CampReplica Camp { get; } = new();
    private PartyAction? next;
    public bool Request(PartyAction action)=>Connected && Interlocked.CompareExchange(ref next,action,null)==null;
    public bool Busy => busy;
    private static bool Fresh(long at,int lifetime) => (ulong)(Environment.TickCount64-at) < (ulong)lifetime;
    public Snapshot? State => state is {} s && Fresh(s.At,ServerLifetime) ? s.Value : null;
    public Pilot Local => sample is {} s && Fresh(s.At,LinkLifetime) ? s.Local : Pilot.Idle;
    public byte Entry => sample is {} s && Fresh(s.At,LinkLifetime) ? s.Entry : (byte)0;

    // An older lobby echoes the character record but cannot accept Oongka's
    // role. Fill only our own roster row, never the shared game/lobby state.
    internal Snapshot? ForRoster(Snapshot? current)
    {
        if (current is not {HideHost:true,HostReady:true,PlayerLink:6,LinkEpoch:>0} ||
            sample is not {ActiveHero:3,HeroRecord:not null,Local.InWorld:true,Link.Status:6} game ||
            !Fresh(game.At,LinkLifetime) || current.LinkEpoch!=game.Link.Epoch) return current;
        int index=Array.FindIndex(current.Members,m=>m.Id==current.Self && m.ActiveHero==0 &&
            m.HeroRecord==game.HeroRecord && m.Pilot.InWorld && m.Pilot.Scene==game.Local.Scene);
        if (index<0) return current;
        var members=(Member[])current.Members.Clone();
        members[index]=members[index] with { ActiveHero=3 };
        return current with { Members=members };
    }

    internal void EnableAutomaticEntry() => automaticEntry=true;
    internal bool EntrySent => Volatile.Read(ref entryCommand)==Sent;

    // Decide on the frame that actually carries the command. Neither a stale
    // snapshot nor a slow title screen can consume the single entry request.
    internal bool TakeEntry(Snapshot? current, Pilot local, byte stage) =>
        automaticEntry && !busy && stage==1 && !local.InWorld && !local.HasPosition &&
        current is {HostReady:true,HostState:"field_bound"} && ReferenceEquals(current,State) &&
        Interlocked.CompareExchange(ref entryCommand,Sent,Pending)==Pending;
    private (byte State, int Ping) Sync()
    {
        if (state is not {} server) return (0,-1);
        if (!Fresh(server.At,ServerLifetime)) return (7,-1);
        if (server.Value.HostState=="off") return (0,-1);
        if (sample is not {} current || !Fresh(current.At,LinkLifetime)) return (7,-1);
        byte value=WorldStatus(server.Value,current.Local,current.Link);
        return (value,value==6 ? current.Link.Ping : -1);
    }
    public byte SyncState => Sync().State;
    public int HostPing => Sync().Ping;
    public event Action? Toggle;
    public event Action? Exit;

    public Bridge(string[] args)
    {
        if (args is ["--game", var id] && Guid.TryParseExact(id,"N",out _))
        {
            game = "等待游戏";
            _ = Task.Run(() => Game(id, lifetime.Token));
        }
    }

    internal const string DefaultServer = "crimson.meriadoc.net:31337";
    public static bool ValidEndpoint(string endpoint) => Normalize(endpoint) != null;
    internal static string? Normalize(string input)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 259) return null;
        if (Wire.Endpoint(input,out var numeric)) return numeric!.ToString();
        int split=input.LastIndexOf(':');
        if (split is < 3 or > 253 || input.Length-split is < 2 or > 6 ||
            !ushort.TryParse(input.AsSpan(split+1),System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,out var port) || port==0) return null;
        string host=input[..split];
        string[] labels=host.Split('.');
        if (labels.Length<2 || !labels[^1].Any(char.IsAsciiLetter) || IPAddress.TryParse(host,out _) ||
            labels.Any(label=>label.Length is <1 or >63 || label[0]=='-' || label[^1]=='-' ||
                       label.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-'))) return null;
        return $"{host}:{port}";
    }

    internal static bool SameServer(string left,string right) =>
        Normalize(left) is {} first && first.Equals(Normalize(right),StringComparison.OrdinalIgnoreCase);

    // Leave the original hostname in the form and favorites. The launcher
    // selects a single address for saves, the relay and the game panel.
    internal static async Task<(string Endpoint,ClientAccess Access)> RouteAsync(
        string address,CancellationToken stop,string? pairPath=null,string? cacheDirectory=null)
    {
        stop.ThrowIfCancellationRequested();
        string value=Normalize(address) ?? throw new SessionError("请检查服务器地址和端口");
        var original=Environment.GetEnvironmentVariable("CRIMSON_PLAYER_ADDRESS");
        var fixedRoute=Environment.GetEnvironmentVariable("CRIMSON_PLAYER_ENDPOINT");
        var pin=Environment.GetEnvironmentVariable("CRIMSON_SERVER_PIN");
        if (original!=null || fixedRoute!=null || pin!=null ||
            Environment.GetEnvironmentVariable("CRIMSON_PLAYER_NAME")!=null ||
            Environment.GetEnvironmentVariable("CRIMSON_WORLD_ROLE") is "guest" or "solo")
        {
            if (original==null || fixedRoute==null || pin==null || !SameServer(original,value) ||
                !Wire.Endpoint(fixedRoute,out var ep) || ep?.AddressFamily!=AddressFamily.InterNetwork ||
                !value.EndsWith($":{ep.Port}",StringComparison.Ordinal) ||
                Wire.Endpoint(value,out var literal) && !ep.Equals(literal))
                throw new SessionError("启动地址不一致，请从启动器重新进入");
            if (pairPath!=null) throw new SessionError("请使用启动器指定的连接方式");
            return (ep.ToString(), ClientAccess.Pinned(pin));
        }
        // Explicit pairing remains available to internal CLI probes only.
        ClientAccess access;
        if (pairPath!=null)
        {
            try { access=ClientAccess.Paired(Pair.Load(pairPath)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            { throw new SessionError("无法读取配对文件，请检查权限、格式与版本。"); }
        }
        else access=ClientAccess.FirstUse(value, cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CrimsonCoop","Servers"));
        if (Wire.Endpoint(value,out _)) return (value,access);
        int split=value.LastIndexOf(':');
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var addresses=await Dns.GetHostAddressesAsync(value[..split],AddressFamily.InterNetwork,limit.Token);
            foreach(var ip in addresses)
                if (!ip.Equals(IPAddress.Any) && ip.GetAddressBytes()[0] is > 0 and < 224)
                    return (ip.ToString()+value[split..],access);
        }
        catch (SocketException) { }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        { throw new SessionError("域名解析超时，请检查网络"); }
        throw new SessionError("无法解析服务器域名，请检查地址");
    }
    public static bool ValidName(string name) => Wire.Name(name);
    public bool Chat(string text) => Connected && Wire.Message(text) && queue?.Writer.TryWrite((text,false)) == true;
    public bool Rally() => Connected && Local.HasPosition && !Local.Paused &&
                           queue?.Writer.TryWrite((null,true)) == true;

    // Keep the CLI's one-shot request separate from the panel's read-only stream.
    internal static Task<string> CheckWorldAsync(string endpoint, string name, string pairPath, CancellationToken token)
        => InspectWorldAsync(endpoint, name, null, token, pairPath);

    internal static async Task<string> InspectWorldAsync(string endpoint, string name,
        Action<HostView>? receive, CancellationToken token,string? pairPath=null)
    {
        try
        {
            var route=await RouteAsync(endpoint,token,pairPath);
            if (receive == null) return await WorldSession.CheckAsync(route.Endpoint, name, route.Access, token);
            await WorldSession.WatchAsync(route.Endpoint, name, route.Access, receive, token);
            return "服务端已结束检查。";
        }
        catch (AuthenticationException) { throw new SessionError("请核对服务器证书和系统时间。"); }
        catch (SocketException) { throw new SessionError("无法连接服务器，请检查地址和端口。"); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            throw new SessionError("世界检查响应无效，请核对两端版本。");
        }
        catch (IOException) { throw new SessionError("世界检查连接已中断，请核对服务器版本。"); }
    }

    public void Connect(string endpoint, string name, string? pairPath=null)
    {
        if (busy || Connected) return;
        if (!ValidEndpoint(endpoint) || !ValidName(name)) { status = "请检查地址、端口和昵称"; return; }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var pending = Channel.CreateBounded<(string? Message, bool Mark)>(8);
        connection = cts;
        queue = pending;
        busy = true;
        Interlocked.CompareExchange(ref entryCommand,Pending,Cancelled);
        status = "正在连接…";
        _ = Task.Run(async () => {
            string reason;
            try
            {
                var route=await RouteAsync(endpoint,cts.Token,pairPath);
                Interlocked.Exchange(ref next,null);
                Camp.Reset();
                await Session.Run(route.Endpoint, name, route.Access, () => {
                    pending.Reader.TryRead(out var item);
                    var live=sample is {} value && Fresh(value.At,LinkLifetime) ? value : null;
                    return new Update(live?.Local ?? Pilot.Idle, item.Message, item.Mark,live?.Link.Epoch,Interlocked.Exchange(ref next,null),live?.HeroRecord,live?.FocusActive==true && Fresh(live.At,500),live?.ActiveHero??0,live is {Local.InWorld:true,Local.Paused:false,Link.Status:6} ? Camp.Poll() : null);
                }, s => {
                    if (cts.IsCancellationRequested) return;
                    if(!s.HostReady || s.PlayerLink is not (3 or 6) || s.LinkEpoch!=sample?.Link.Epoch ||
                       (State?.LinkEpoch is {} previous && previous!=s.LinkEpoch)) Camp.Reset();
                    else if(s.Camp is {} campReply) Camp.Receive(campReply);
                    state = new(s,Environment.TickCount64);
                    status = "已连接"; busy = false;
                }, cts.Token);
                reason = "已断开";
            }
            catch (SessionError e) { reason = e.Message; }
            catch (AuthenticationException) { reason = "请核对服务器证书和系统时间"; }
            catch (OperationCanceledException) { reason = "连接超时"; }
            catch (SocketException) { reason = "无法连接，请检查地址和端口"; }
            catch (Exception e) when (e is InvalidDataException or JsonException) { reason = "协议数据无效"; }
            catch (Exception) { reason = "连接已中断"; }
            finally { Camp.Reset(); pending.Writer.TryComplete(); }
            Interlocked.CompareExchange(ref entryCommand,Cancelled,Pending);
            status = cts.IsCancellationRequested ? "已断开" : reason;
            connection = null;
            cts.Dispose();
            state = null;
            busy = false;
        });
    }

    public void Disconnect()
    {
        Interlocked.CompareExchange(ref entryCommand,Cancelled,Pending);
        try { connection?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    internal static Pilot Decode(byte[] input)
    {
        if (input.Length != 36 || input[0] is not (2 or 3 or 4 or 5 or 6) || input[1] > 1 || input[2] > 15 || input[3] != 0)
            throw new InvalidDataException();
        int f = input[2];
        float F(int i) => BitConverter.ToSingle(input, i);
        var sample = new Pilot((f&1)!=0, (f&2)!=0, BitConverter.ToUInt32(input,4), (f&4)!=0,
            F(8),F(12),F(16),F(20),(f&8)!=0,F(24),F(28));
        if (!sample.Valid() || input[1] == 0 && sample != Pilot.Idle) throw new InvalidDataException();
        return sample;
    }

    // Limited visual data only. No arbitrary game packets, paths, addresses or commands.
    internal static byte[] Encode(Snapshot? s)
    {
        using var mem = new MemoryStream();
        using var bin = new BinaryWriter(mem);
        var peers = s?.VisibleMembers.Where(m => m.Id != s.Self && m.Pilot.HasPosition).ToArray() ?? [];
        bin.Write((byte)2);
        bin.Write((byte)peers.Length);
        bin.Write((byte)(s?.Rally is null ? 0 : 1));
        bin.Write((byte)0);
        foreach (var m in peers)
        {
            var p = m.Pilot;
            bin.Write(m.Id); bin.Write(p.Scene);
            bin.Write(p.X); bin.Write(p.Y); bin.Write(p.Z); bin.Write(p.Yaw);
            bin.Write(p.HasVitals ? p.Hp/p.MaxHp : -1f);
            bin.Write(p.Paused ? 1 : 0);
            bin.Write(System.Text.Encoding.Unicode.GetBytes(m.Name.PadRight(21,'\0')));
        }
        if (s?.Rally is {} r)
        {
            bin.Write(r.Scene); bin.Write(r.X); bin.Write(r.Y); bin.Write(r.Z);
        }
        return mem.ToArray();
    }

    internal sealed record LinkSample(byte Status,int Ping,Pilot Peer,ulong? Epoch=null);

    internal static byte WorldStatus(Snapshot? s, Pilot local, LinkSample link)
    {
        if (s == null || s.HostState == "off") return 0;
        if (link.Status >= 7 || s.PlayerLink >= 7 || link.Ping is < -1 or >= LinkLifetime) return 7;
        if (!s.HostReady || s.HostState!="field_bound") return 1;
        var host = s.HideHost ? null : s.Host;
        if (!s.HideHost && host is not { InWorld:true }) return 1;
        var mine = s.Members.FirstOrDefault(m => m.Id == s.Self)?.Pilot;
        if (!local.InWorld || mine is not { InWorld:true }) return 2;
        var peer=link.Peer;
        if (!local.Valid() || !mine.Valid() || host?.Valid()==false || !peer.Valid()) return 7;
        if (host?.Paused==true || local.Paused || mine.Paused || peer.Paused ||
            link.Status==3 || s.PlayerLink==3) return 3;
        if ((host!=null && host.Scene!=local.Scene) || mine.Scene!=local.Scene ||
            (peer.InWorld && peer.Scene!=local.Scene) || link.Status==4 || s.PlayerLink==4) return 4;
        if (link.Status==1 || s.PlayerLink==1) return 1;
        if (!local.HasPosition || !mine.HasPosition || link.Status is 0 or 2 || s.PlayerLink==2 ||
            !peer.InWorld || (!s.HideHost && (host?.HasPosition!=true || !peer.HasPosition))) return 2;
        // A private host sends scene and pause state but no coordinates. Both
        // independently confirmed links and a fresh RTT are still mandatory.
        if (link.Epoch != s.LinkEpoch || link.Epoch == 0 ||
            link.Epoch.HasValue && s.SyncedGuests is not (>= 1 and <= Wire.MaxMembers)) return 5;
        return link.Status==6 && s.PlayerLink==6 && link.Ping>=0 ? (byte)6 : (byte)5;
    }

    internal static string Describe(byte status) => status switch {
        1 => "等待世界加载", 2 => "等待进入世界", 3 => "同步已暂停", 4 => "所在场景不同",
        5 => "等待双向确认", 6 => "角色状态已同步", 7 => "角色同步中断", _ => "世界未开启"
    };

    // Protocol 3 is local to the game's named pipe. The additional roster is
    // independent of the projected figures: include the local player and non-positioned peers.
    internal static byte[] OverlayFrame(Snapshot? snapshot, Pilot me, LinkSample link,bool allowSlow=false)
    {
        if (snapshot==null) return [3,0,0,0,0,255,0,0];
        if (snapshot.Members.Length is 0 or > Wire.MaxMembers ||
            snapshot.Members.Any(m=>m.Id<=0 || m.PingMs is < 0 or > Wire.MaxPingMs))
            throw new InvalidDataException();
        var rows=snapshot.VisibleMembers.OrderByDescending(m=>m.Id==snapshot.Self)
            .ThenBy(m=>m.Id).ToArray();
        if (snapshot.Self<=0 || rows[0].Id!=snapshot.Self ||
            rows.Select(m=>m.Id).Distinct().Count()!=rows.Length) throw new InvalidDataException();
        using var stream = new MemoryStream(1300);
        using var writer = new BinaryWriter(stream);
        var old = Encode(snapshot);
        old[0]=3;
        writer.Write(old);
        byte sync=WorldStatus(snapshot,me,link);
        writer.Write((byte)rows.Length);
        writer.Write((byte)0);
        writer.Write(sync);
        writer.Write((byte)(allowSlow && sync==6 && snapshot.Party?.TimeScale==.5f ? 3 : 1));
        foreach(var row in rows)
        {
            var p=row.Pilot;
            int ping=row.Id==0 ? (sync==6 ? link.Ping : -1) : row.PingMs ?? -1;
            if (!Wire.Name(row.Name) || !p.Valid()) throw new InvalidDataException();
            writer.Write(row.Id);
            writer.Write(ping);
            writer.Write((p.InWorld?1:0)|(p.Paused?2:0)|(p.HasPosition?4:0)|(p.HasVitals?8:0));
            writer.Write(p.Scene); writer.Write(p.Hp); writer.Write(p.MaxHp);
            writer.Write(System.Text.Encoding.Unicode.GetBytes(row.Name.PadRight(21,'\0')));
        }
        return stream.ToArray();
    }

    private async Task Game(string id, CancellationToken ct)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "CrimsonCoop-" + id, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                System.Security.Principal.TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(15000, ct);
            var data = new byte[36];
            var peer = new byte[36];
            var epoch = new byte[8];
            var donation = new byte[8];
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                timeout.CancelAfter(5000);
                await pipe.ReadExactlyAsync(data,timeout.Token);
                bool campPipe=data[3] is 1 or 2 or 3 or 6 or 7 && data[0] is >=4 and <=6 &&
                    (data[33]==6 || data[33]==3 && data[3]==1);
                bool hasDonation=campPipe && (data[3]&1)!=0;
                bool wantsStock=campPipe && (data[3]&2)!=0;
                bool wantsTotals=campPipe && (data[3]&4)!=0;
                if(campPipe)data[3]=0;
                var local = Decode(data);
                LinkSample link;
                if(data[0]>=3)
                {
                    await pipe.ReadExactlyAsync(peer,timeout.Token);
                    int ping=BitConverter.ToInt32(peer,32);
                    // v6 bits 2..3 report the observed hero, separate from entry and hotkeys.
                    if ((data[0]==6 ? (data[32]>>2) is not (1 or 2 or 3) : data[32]>3) || data[33]>7 || data[34]>8 || (data[0]>=5 ? (data[35]&~64) is 0 or >32 || !local.InWorld || data[33]!=6 : data[35]!=0) ||
                        peer[0]!=3 || peer[1]!=1 || ping is < -1 or >= LinkLifetime)
                        throw new InvalidDataException();
                    // Pipe v4 appends the local WorldLink session epoch. A
                    // reconnect must wait for acknowledgement of this epoch.
                    if (data[0]>=4) await pipe.ReadExactlyAsync(epoch,timeout.Token);
                    link=new(data[33],ping,Decode(peer),data[0]>=4 ? BitConverter.ToUInt64(epoch) : null);
                }
                else link=new(0,-1,Pilot.Idle);
                if(hasDonation) {
                    await pipe.ReadExactlyAsync(donation,timeout.Token);
                    if(local.InWorld && link.Epoch is >0 && State is {HostReady:true,PlayerLink:3 or 6} synced &&
                       synced.LinkEpoch==link.Epoch)
                        Camp.ObserveDonation(BitConverter.ToUInt64(donation));
                }
                byte entry=data[0]>=3 ? data[34] : (byte)0;
                sample = new(local,link,Environment.TickCount64,entry,data[0]>=5 ? (byte)((data[35]&~64)-1) : null,(data[35]&64)!=0,(byte)(data[32]>>2));
                attached = true;
                game = data[1] == 0 ? "游戏版本不支持 · 仅聊天" : !local.InWorld ? "等待角色入场" :
                    !local.HasPosition ? "已入场 · 定位中" : local.Paused ? "游戏已暂停" : "已进入场景";
                if ((data[32]&1)!=0) Toggle?.Invoke();
                if ((data[32]&2)!=0) Rally();
                var current=State;
                var response=data[0]>=3 ? OverlayFrame(current,local,link,data[0]>=5 && state is {} fresh && ReferenceEquals(fresh.Value,current) && Fresh(fresh.At,500)) : Encode(current);
                if (data[1]==1 && TakeEntry(current,local,entry)) response[3]=1;
                await pipe.WriteAsync(response,timeout.Token);
                if(wantsStock){
                    ulong active=WorldStatus(current,local,link)==6 ? link.Epoch??0 : 0;
                    await pipe.WriteAsync(Camp.NativeStock(active,wantsTotals),timeout.Token);
                }
            }
        }
        catch (Exception) { game = "游戏连接已断开"; }
        finally
        {
            attached = false; sample = null;
            Disconnect();
            if (!ct.IsCancellationRequested) Exit?.Invoke();
        }
    }
    public void Dispose() { lifetime.Cancel(); lifetime.Dispose(); }
}
