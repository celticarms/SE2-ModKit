namespace SE2ML;

public readonly record struct HudRect(float X,float Y,float Width,float Height)
{
    public bool Contains(float x,float y) => x>=X && x<X+Width && y>=Y && y<Y+Height;
}

public enum HudIcon { Check, Warning, Target, Power }

public static class HudWidgets
{
    /// <summary>Draw in client pixels once per gameplay frame. Dispose to unsubscribe.</summary>
    public static IDisposable AddHud(this ModContext api, Action<HudCanvas> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        return api.OnClientFrame(frame =>
        {
            if (frame.Gui.HudVisible()) draw(new(api,frame));
        });
    }

    internal static bool HudVisible(this GuiState gui) =>
        gui.UIVisible && gui.Width>0 && gui.Height>0 &&
        (gui.Screen==null || gui.Screen.EndsWith("HUDScreen",StringComparison.OrdinalIgnoreCase));

    /// <summary>Project a world point through a rigid SE2 camera. Reject behind-camera and off-screen points.</summary>
    public static bool TryProject(this CameraInfo camera,WorldPoint point,out HudPoint pixel)
    {
        pixel=default;
        if(camera.Width<=0 || camera.Height<=0) return false;
        var m=camera.World;
        var p=camera.Projection;
        double dx=point.X-m.M41, dy=point.Y-m.M42, dz=point.Z-m.M43;
        double x=dx*m.M11+dy*m.M12+dz*m.M13;
        double y=dx*m.M21+dy*m.M22+dz*m.M23;
        double z=dx*m.M31+dy*m.M32+dz*m.M33;
        double w=x*p.M14+y*p.M24+z*p.M34+p.M44;
        if(!double.IsFinite(w) || w<Math.Max(camera.NearPlane,1e-5)) return false;
        double u=(x*p.M11+y*p.M21+z*p.M31+p.M41)/w;
        double v=(x*p.M12+y*p.M22+z*p.M32+p.M42)/w;
        if(!(Math.Abs(u)<=1 && Math.Abs(v)<=1)) return false;
        pixel=new((float)((1+u)*camera.Width*.5),(float)((1-v)*camera.Height*.5));
        return true;
    }
}

/// <summary>Immediate mode. Use only within the AddHud callback. Input is observed and never consumed.</summary>
public readonly partial struct HudCanvas
{
    private readonly ModContext api;
    public ClientFrame Frame { get; }
    internal HudCanvas(ModContext api,ClientFrame frame) { this.api=api; Frame=frame; }
    public void Fill(HudRect r,HudColor color)
    {
        if(!(r.Width>0 && r.Height>0)) return;
        float x=r.X,y=r.Y,right=x+r.Width,bottom=y+r.Height;
        ClientAccess.AddShape(api,new(DrawKind.ScreenQuad,new(x,y,0),new(right,y,0),
            new(right,bottom,0),new(x,bottom,0),color));
    }

    public void Panel(HudRect r,HudColor accent)
    {
        Fill(r,new(9,24,33,224));
        Fill(r with { Width=Math.Min(4,r.Width) },accent);
    }

    public void Progress(HudRect r,double fraction,HudColor color)
    {
        Fill(r,new(53,74,85));
        if(double.IsFinite(fraction)) Fill(r with { Width=r.Width*(float)Math.Clamp(fraction,0,1) },color);
    }

    public void Label(HudPoint at,string text,HudColor color,float scale=.7f) =>
        api.DrawHudText(text,at.X,at.Y,color,scale);

    public void Icon(HudPoint center,HudIcon icon,HudColor color,float radius=10)
    {
        var owner=api;
        void Stroke(float x,float y,float u,float v) =>
            owner.DrawHudLine(new(center.X+x*radius,center.Y+y*radius),
                new(center.X+u*radius,center.Y+v*radius),color,Math.Max(1,radius*.21f));
        switch(icon)
        {
            case HudIcon.Check:
                Stroke(-1,0,-.35f,.7f); Stroke(-.35f,.7f,1,-.75f); break;
            case HudIcon.Warning:
                Stroke(-1,.85f,0,-1); Stroke(0,-1,1,.85f); Stroke(1,.85f,-1,.85f);
                Stroke(0,-.36f,0,.21f); Stroke(0,.42f,0,.59f); break;
            case HudIcon.Target:
                Stroke(-1,0,0,-1); Stroke(0,-1,1,0); Stroke(1,0,0,1); Stroke(0,1,-1,0); break;
            case HudIcon.Power:
                Stroke(.28f,-1,-.55f,.12f); Stroke(-.55f,.12f,.55f,-.12f); Stroke(.55f,-.12f,-.28f,1); break;
        }
    }

    /// <summary>Pin a label to a point in world metres. No depth or visibility query.</summary>
    public bool Marker(WorldPoint world,string text,HudColor color)
    {
        if(Frame.Session.Camera is not { } camera || !camera.TryProject(world,out var pixel)) return false;
        var at=new HudPoint(pixel.X*Frame.Gui.Width/camera.Width,pixel.Y*Frame.Gui.Height/camera.Height);
        Icon(at,HudIcon.Target,color);
        Label(new(at.X+16,at.Y-10),text,color,.6f);
        return true;
    }

    /// <summary>True on a hotkey press or a visible cursor left press in the bounds.
    /// Hotkeys use virtual key codes. Zero disables keyboard activation.</summary>
    public bool Button(HudRect r,string text,int hotkey=0)
    {
        bool enabled=Frame.Gui.Focused && HudCursor.Captured==null;
        bool hover=enabled && Frame.Gui.CursorVisible && r.Contains(Frame.Mouse.X,Frame.Mouse.Y);
        bool pressed=enabled && (Frame.Pressed(hotkey) || hover && Frame.Pressed(MouseButtons.Left));
        Fill(r,pressed ? new(18,140,128) : hover ? new(42,94,110) : new(26,58,72));
        api.DrawHudText(text,r.X+r.Width/2,r.Y+r.Height/2-11,HudColor.White,.65f,HudAlignment.Center);
        return pressed;
    }

    public bool Toggle(HudRect r,string text,bool value,int hotkey=0) =>
        Button(r,text+(value ? "  ON" : "  OFF"),hotkey) ? !value : value;
}
