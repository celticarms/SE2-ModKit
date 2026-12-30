namespace SE2ML;

[Flags]
public enum MouseButtons { None=0, Left=1, Middle=2, Right=4, X1=8, X2=16 }

public readonly record struct PointerSnapshot(float X,float Y,float DeltaX,float DeltaY,int WheelDelta,MouseButtons Buttons)
{
    public bool Down(MouseButtons button) => button!=MouseButtons.None && (Buttons & button)==button;
}

public sealed record GuiState(bool Focused,bool CursorVisible,bool UIVisible,string? Screen,
    string? TerminalPage,int Width,int Height)
{
    public bool TerminalOpen { get; init; }
    public bool ChatOpen { get; init; }
    public static readonly GuiState Unavailable=new(false,false,false,null,null,0,0);
}

public sealed partial record ClientFrame
{
    public PointerSnapshot Mouse { get; init; }
    public PointerSnapshot PreviousMouse { get; init; }
    public int ScrollWheel { get; init; }
    public GuiState Gui { get; init; }=GuiState.Unavailable;
    public bool Pressed(MouseButtons button) => Mouse.Down(button) && !PreviousMouse.Down(button);
    public bool Released(MouseButtons button) => !Mouse.Down(button) && PreviousMouse.Down(button);
}

public readonly record struct WorldPoint(double X,double Y,double Z);
public readonly record struct HudPoint(float X,float Y);
internal enum DrawKind { Line, Triangle, Quad, ScreenLine, ScreenQuad }
internal readonly record struct DrawShape(DrawKind Kind,WorldPoint A,WorldPoint B,WorldPoint C,WorldPoint D,
    HudColor Color,float Thickness=0)
{
    internal BillboardTexture? Texture { get; init; }
    internal TextureUv UvA { get; init; }
    internal TextureUv UvB { get; init; }
    internal TextureUv UvC { get; init; }
}

public sealed partial class ModContext
{
    /// <summary>Draw camera-facing or oriented geometry on the HUD. Points are in world metres.</summary>
    public void DrawBillboard(WorldPoint a,WorldPoint b,WorldPoint c,WorldPoint d,HudColor tint) =>
        ClientAccess.AddShape(this,new(DrawKind.Quad,a,b,c,d,tint));
    public void DrawTriangle(WorldPoint a,WorldPoint b,WorldPoint c,HudColor tint) =>
        ClientAccess.AddShape(this,new(DrawKind.Triangle,a,b,c,default,tint));
    public void DrawWorldLine(WorldPoint a,WorldPoint b,HudColor tint,float thickness) =>
        ClientAccess.AddShape(this,new(DrawKind.Line,a,b,default,default,tint,thickness));
    public void DrawHudLine(HudPoint a,HudPoint b,HudColor tint,float pixels=1) =>
        ClientAccess.AddShape(this,new(DrawKind.ScreenLine,new(a.X,a.Y,0),new(b.X,b.Y,0),default,default,tint,pixels));
}

internal static partial class ClientAccess
{
    [ThreadStatic] private static List<DrawShape>? shapes;
    internal static void AddShape(ModContext owner,DrawShape shape)
    {
        if(drawing!=owner || shapes==null) throw new InvalidOperationException("Draw inside OnClientFrame.");
        if(shapes.Count<4096 && shape.Color.A!=0) shapes.Add(shape);
    }
}
