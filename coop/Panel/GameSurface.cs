using System.Runtime.InteropServices;

namespace CrimsonCoop.PanelApp;

// The game keeps ownership of this borderless tool window. It is never a
// desktop-wide topmost window. The native passive HUD is a separate game child.
internal sealed class GameSurface(nint owner, uint process, bool quiet)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window,out Bounds rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window,ref Point p);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] private static extern nint SetOwner(nint hwnd,int index,nint target);
    public bool Quiet {get;} = quiet;
    public uint GamePid => process;
    public bool Alive => GetWindowThreadProcessId(owner,out var current)!=0 && current==process;
    public bool InFront(Form menu)
    {
        var active=GetForegroundWindow();
        return active==owner || active==menu.Handle;
    }
    public static GameSurface? Parse(string[] args)
    {
        if(args is not ["--game",var id,"--surface",var handle,"quiet" or "menu"] ||
           !Guid.TryParseExact(id,"N",out _) || !nint.TryParse(handle,out var hwnd) || hwnd==0 ||
           GetWindowThreadProcessId(hwnd,out var pid)==0 || pid==0) return null;
        return new GameSurface(hwnd,pid,args[4]=="quiet");
    }
    public void Attach(Form menu)
    {
        if (Alive) SetOwner(menu.Handle,-8,owner); // GWLP_HWNDPARENT for a top-level popup
    }
    public void ReturnToGame(Form menu)
    {
        bool restore=InFront(menu);
        menu.Hide();
        if (restore && Alive && !IsIconic(owner)) SetForegroundWindow(owner);
    }
    internal static Rectangle Dock(Rectangle area,int dpi)
    {
        int Scale(int n)=> (int)Math.Round(n*dpi/96.0);
        int inset=Math.Min(Scale(20),Math.Max(0,(area.Width-Scale(432))/2));
        int width=Math.Min(Scale(448),area.Width-2*inset);
        int height=Math.Min(Scale(704),area.Height-2*Math.Min(Scale(16),area.Height/20));
        return new(area.Right-inset-width,area.Y+(area.Height-height)/2,width,height);
    }
    public bool Position(Form menu)
    {
        Point origin=default;
        if (!Alive || !IsWindowVisible(owner) || IsIconic(owner) ||
            !GetClientRect(owner,out var rect) || rect.Right<320 || rect.Bottom<240 ||
            !ClientToScreen(owner,ref origin)) return false;
        Rectangle target=Dock(new Rectangle(origin,new Size(rect.Right,rect.Bottom)),menu.DeviceDpi);
        if(menu.Bounds!=target) menu.Bounds=target;
        return true;
    }
}
