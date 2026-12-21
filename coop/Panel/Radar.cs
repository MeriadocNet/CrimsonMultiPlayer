using System.Drawing.Drawing2D;
using CrimsonCoop;

namespace CrimsonCoop.PanelApp;

internal static class Map
{
    private static readonly Color[] Colors = [Style.Jade, Color.SkyBlue, Color.Plum, Color.PeachPuff, Color.LightGreen];
    internal static Color ColorFor(int memberId, int self) => memberId == self ? Style.Ink : Colors[memberId % Colors.Length];
    internal static bool Visible(Pilot me, Pilot them) =>
        me.InWorld && them.InWorld && me.Scene == them.Scene && me.HasPosition && them.HasPosition;
    internal static float Distance(Pilot from, float x, float y, float z)
    {
        float dx = from.X - x, dy = from.Y - y, dz = from.Z - z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    internal static string Objective(Snapshot? state, Pilot me)
    {
        if (state?.Rally is not { } marker)
            return "发起后，至少两人须在 90 秒内进入 6 米范围";
        string distance = !me.InWorld || marker.Scene != me.Scene ? "其他场景"
            : !me.HasPosition ? "定位中" : $"{Distance(me, marker.X, marker.Y, marker.Z):0.0} 米";
        return $"{marker.SecondsLeft} 秒   ·   {distance}   ·   {marker.Name} 发起";
    }
}

internal sealed class Radar : Control
{
    private Snapshot? state;
    private Pilot? me;

    internal Radar()
    {
        AccessibleName = "队伍雷达，金色菱形为集合点，白色箭头为自己";
        DoubleBuffered = true;
        ResizeRedraw = true;
        Margin = Padding.Empty;
        BackColor = Style.Ground;
        Dock = DockStyle.Fill;
        Font = Style.Face(8.5f);
    }

    internal void UpdateMap(Snapshot? next, Pilot local)
    {
        if (me == local && state == next) return;
        me = local;
        state = next;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = DeviceDpi / 96f;
        float cx = ClientSize.Width * .5f, cy = ClientSize.Height * .5f;
        float radius = MathF.Min(cx, cy) - 18 * scale;
        if (radius <= 0) return;
        using var grid = new Pen(Style.Edge);
        using var ticks = new Pen(Style.Subtle, scale);
        for (int ring = 1; ring <= 3; ring++)
        {
            float r = radius * ring / 3;
            g.DrawEllipse(grid, cx - r, cy - r, r * 2, r * 2);
        }
        g.DrawLine(grid, cx, cy - radius, cx, cy + radius);
        g.DrawLine(grid, cx - radius, cy, cx + radius, cy);
        for (int i = 0; i < 48; i++)
        {
            float theta = MathF.PI * i / 24, ux = MathF.Cos(theta), uy = MathF.Sin(theta);
            float inner = radius - (i % 4 == 0 ? 6 : 3) * scale;
            g.DrawLine(i % 4 == 0 ? ticks : grid, cx + ux * radius, cy + uy * radius, cx + ux * inner, cy + uy * inner);
        }
        using var text = new SolidBrush(Style.Subtle);
        using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("+Z", Font, text, cx, cy - radius - 9 * scale, centered);
        if (me is not { InWorld: true, HasPosition: true })
        {
            g.DrawString("等待角色定位", Font, text, cx, cy, centered);
            return;
        }

        float span = 50;
        void Fit(float x, float z)
        {
            float distance = float.Hypot(x - me.X, z - me.Z);
            while (span < 6400 && distance > span) span *= 2;
        }
        bool hasMarker = state?.Rally is { } mark && mark.Scene == me.Scene;
        if (hasMarker) Fit(state!.Rally!.X, state.Rally.Z);
        foreach (var member in state?.VisibleMembers ?? [])
            if (member.Id != state!.Self && Map.Visible(me, member.Pilot)) Fit(member.Pilot.X, member.Pilot.Z);
        g.DrawString($"{span} m", Font, text, cx, cy + radius + 9 * scale, centered);

        PointF PointFor(float x, float z)
        {
            float dx = x - me.X, dz = z - me.Z;
            float k = (radius - 7 * scale) / MathF.Max(span, float.Hypot(dx, dz));
            return new PointF(cx + dx * k, cy - dz * k);
        }
        if (hasMarker)
        {
            var p = PointFor(state!.Rally!.X, state.Rally.Z);
            float d = 10 * scale;
            using var target = new Pen(Style.Gold, 2 * scale);
            g.DrawPolygon(target, new PointF[] { new(p.X, p.Y-d), new(p.X+d, p.Y), new(p.X, p.Y+d), new(p.X-d, p.Y) });
        }
        foreach (var member in state?.VisibleMembers ?? [])
        {
            if (member.Id == state!.Self || !Map.Visible(me, member.Pilot)) continue;
            var p = PointFor(member.Pilot.X, member.Pilot.Z);
            using var friend = new SolidBrush(Map.ColorFor(member.Id, state.Self));
            float d = 4 * scale;
            g.FillEllipse(friend, p.X-d, p.Y-d, d*2, d*2);
            g.DrawString(member.Id.ToString(), Font, friend, p.X, p.Y-12*scale, centered);
        }
        g.TranslateTransform(cx, cy);
        g.RotateTransform(me.Yaw * 180 / MathF.PI);
        g.ScaleTransform(scale, scale);
        g.FillPolygon(Brushes.White, new PointF[] { new(0,-8), new(6,6), new(0,3), new(-6,6) });
    }
}

internal sealed class Roster : ScrollableControl
{
    private int hostPing=-1;
    private Snapshot? state;
    private Pilot? me;
    private int LineHeight => LogicalToDeviceUnits(54);

    private BossView? Fight => me is {InWorld:true} && state?.Party?.Boss is {} b && b.Scene==me.Scene ? b : null;
    internal Roster()
    {
        AccessibleName = "在线玩家及距离";
        DoubleBuffered = true;
        ResizeRedraw = true;
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Font = Style.Face(9.5f);
    }

    internal void UpdateList(Snapshot? next, Pilot local, int hostMs=-1)
    {
        if (me == local && state == next && hostPing==hostMs) return;
        hostPing=hostMs;
        me = local;
        state = next;
        AutoScrollMinSize = new Size(0, ((state?.VisibleMembers.Length ?? 0)+(Fight==null ? 0 : 1)) * LineHeight);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int y = AutoScrollPosition.Y;
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        void Print(string value, int row, Color color, int reserve=0)
        {
            var rect = new Rectangle(0, y + row * LineHeight / 2, Math.Max(0,ClientSize.Width-reserve), LineHeight / 2);
            TextRenderer.DrawText(e.Graphics, value, Font, rect, color, flags);
        }
        if (me is null || state?.VisibleMembers.Length is not > 0)
        {
            Print("暂无在线队员", 0, Style.Ink);
            Print("连接后显示距离与角色状态", 1, Style.Subtle);
            return;
        }
        if(Fight is {} boss)
        {
            static string TimeLabel(long? left,long spent) => left.HasValue ? $"剩 {(left.Value+999)/1000}s" : $"已过 {spent/1000}s";
            Print($"Boss  {boss.Hp}/{boss.MaxHp}  阶段 {boss.Phase}",0,Style.Gold);
            Print($"挑战{TimeLabel(boss.RemainingMs,boss.ElapsedMs)}  阶段{TimeLabel(boss.PhaseRemainingMs,boss.PhaseElapsedMs)}",1,Style.Subtle);
            y+=LineHeight;
        }
        foreach (var member in state.VisibleMembers.OrderByDescending(m => m.Id == state.Self))
        {
            var pilot = member.Pilot;
            bool self = member.Id == state.Self;
            int ms=member.Id==0 ? hostPing : member.PingMs ?? -1;
            int right=LogicalToDeviceUnits(68);
            var hero=member.ActiveHero switch {
                1=>" · 克里夫",2=>" · 德米安",3=>" · 翁卡",
                _ when member.HeroRecord.HasValue=>" · 角色待确认",
                _=>member.CharacterChoice switch {1=>" · 偏好克里夫",2=>" · 偏好德米安",3=>" · 偏好翁卡",_=>""}
            };
            Print($"{member.Name}{(self ? "  (我)" : "")}{hero}",0,Map.ColorFor(member.Id,state.Self),right);
            TextRenderer.DrawText(e.Graphics, ms<0 ? "—" : $"{ms} ms",Font,
                new Rectangle(ClientSize.Width-right,y,right,LineHeight/2),
                ms<0 ? Style.Subtle : ms<100 ? Style.Jade : ms<200 ? Style.Gold : Style.Coral,
                flags|TextFormatFlags.Right);
            string info = !pilot.InWorld ? "未进场" : !pilot.HasPosition ? "等待定位" :
                self || !me.InWorld ? $"场景 {pilot.Scene}" : pilot.Scene != me.Scene ? "其他场景" :
                !Map.Visible(me, pilot) ? "等待定位" : $"{Map.Distance(me, pilot.X, pilot.Y, pilot.Z):0.0} 米";
            if (pilot.Paused) info += "  ·  暂停";
            if (pilot.HasVitals && pilot.MaxHp > 0) info += $"  ·  生命 {pilot.Hp/pilot.MaxHp:0%}";
            Print(info, 1, Style.Subtle);
            y += LineHeight;
        }
    }
}

