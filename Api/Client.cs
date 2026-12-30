using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;

namespace SE2ML;

/// <summary>Unrotated size is in 25 cm grid cells. The GUID is the SE2 definition ID.</summary>
public sealed record BlockDefinitionInfo(Guid Id, string Subtype, string DisplayName, GridCell Size,
    float Mass, int PCU, float MaxIntegrity, float FunctionalRatio, bool CreativeOnly)
{
    public CubeGeometry? Geometry { get; init; }
}

public readonly record struct CameraMatrix(
    double M11,double M12,double M13,double M14,double M21,double M22,double M23,double M24,
    double M31,double M32,double M33,double M34,double M41,double M42,double M43,double M44);

public sealed record CameraInfo(int Width, int Height, float FieldOfView, float NearPlane,
    CameraMatrix World, CameraMatrix Projection)
{
    public CameraControlInfo? Controller { get; init; }
    public float? FarPlane { get; init; }
    public WorldPoint? PreviousPosition { get; init; }
}

public sealed partial record SessionInfo(string Name, bool IsServer, bool IsDedicated, bool? Creative,
    TimeSpan? Elapsed, DateTime? GameTime, long? LocalPlayerId, CameraInfo? Camera)
{
    public Version? GameVersion { get; init; }
    public ClientConfiguration Configuration { get; init; }=new();
    public System.Collections.Immutable.ImmutableArray<PlanetInfo> Planets { get; init; }=[];
}

/// <summary>Virtual key numbers supported by the SE2 keyboard device, captured once per client update.</summary>
public readonly record struct KeyboardState(ulong A, ulong B, ulong C, ulong D)
{
    public bool Down(int key) => key is >0 and <256 &&
        ((key switch { <64 => A, <128 => B, <192 => C, _ => D }) & (1UL << (key & 63))) != 0;
    internal KeyboardState With(int key)
    {
        if(key is <=0 or >=256) return this;
        ulong mask=1UL << (key & 63);
        return key switch { <64 => this with { A=A|mask }, <128 => this with { B=B|mask },
            <192 => this with { C=C|mask }, _ => this with { D=D|mask } };
    }
}

public sealed partial record ClientFrame(long Number, SessionInfo Session, KeyboardState Keys, KeyboardState Previous)
{
    /// <summary>Text entered during this game frame, empty outside focused gameplay.</summary>
    public string TextInput { get; init; }="";
    public bool Pressed(int key) => Keys.Down(key) && !Previous.Down(key);
    public bool Released(int key) => !Keys.Down(key) && Previous.Down(key);
}

public readonly record struct HudColor(byte R,byte G,byte B,byte A=255)
{
    public static HudColor White => new(255,255,255);
}

public enum HudAlignment { Left, Center, Right }

public interface IHudMessage : IDisposable
{
    bool IsVisible { get; }
    void Update(string text,HudColor color);
    void Reset(int milliseconds);
}

public sealed partial class ModContext
{
    /// <summary>Live world pause state when the native host provides it.</summary>
    public bool? IsPaused => WorldStopping.IsCancellationRequested ? null : ClientAccess.ReadPause?.Invoke();
    public SessionInfo? Session => WorldStopping.IsCancellationRequested ? null : ClientAccess.Current?.Session;
    public ClientFrame? Frame => WorldStopping.IsCancellationRequested ? null : ClientAccess.Current;
    public IReadOnlyDictionary<Guid,BlockDefinitionInfo> BlockDefinitions =>
        WorldStopping.IsCancellationRequested ? FrozenDictionary<Guid,BlockDefinitionInfo>.Empty : ClientAccess.Definitions;

    /// <summary>Runs on the client update. Keep callbacks short. The subscription ends with the world.</summary>
    public IDisposable OnClientFrame(Action<ClientFrame> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return ClientAccess.Listen(this, action);
    }

    /// <summary>Display a local notification. A zero duration keeps it until disposed or world exit.</summary>
    public IHudMessage ShowHud(string text,int milliseconds=2000,HudColor? color=null) =>
        ClientAccess.Show(this,text,milliseconds,color ?? HudColor.White);

    /// <summary>Draw once during OnClientFrame, in pixels relative to the top left.</summary>
    public void DrawHudText(string text,float x,float y,HudColor? color=null,float scale=1f,HudAlignment align=HudAlignment.Left) =>
        ClientAccess.Draw(this,text,x,y,color ?? HudColor.White,scale,align);
}

internal readonly record struct HudText(string Text,float X,float Y,HudColor Color,float Scale,HudAlignment Align=HudAlignment.Left);

internal static partial class ClientAccess
{
    internal static volatile ClientFrame? Current;
    internal static volatile ArmorEdgeRequests? ArmorEdges;
    internal static volatile Func<bool>? ReadPause;
    internal static volatile FrozenDictionary<Guid,BlockDefinitionInfo> Definitions = FrozenDictionary<Guid,BlockDefinitionInfo>.Empty;
    private static readonly object gate=new();
    private static readonly List<Registration> registrations=[];
    [ThreadStatic] private static ModContext? drawing;
    [ThreadStatic] private static List<HudText>? output;

    internal static void Open(SessionInfo info,IEnumerable<BlockDefinitionInfo> definitions)
    {
        lock(gate)
        {
            Definitions=definitions.ToFrozenDictionary(d=>d.Id);
            ArmorEdges=new(Definitions.Values);
            Current=new(0,info,default,default);
        }
    }

    internal static void Close()
    {
        Registration[] pending;
        lock(gate)
        {
            Current=null;
            ArmorEdges=null;
            ReadPause=null;
            Definitions=FrozenDictionary<Guid,BlockDefinitionInfo>.Empty;
            pending=registrations.ToArray();
        }
        foreach(var item in pending) item.Dispose();
    }

    private sealed class Registration(ModContext owner,Action<ClientFrame>? callback,string? text,int duration,HudColor color) : IHudMessage
    {
        internal readonly ModContext Owner=owner;
        internal readonly Action<ClientFrame>? Callback=callback;
        internal string? Text { get; private set; }=text;
        internal HudColor Color { get; private set; }=color;
        internal readonly CancellationToken Token=owner.WorldStopping;
        private long? started;
        public bool IsVisible => Active && Text!=null;
        public void Update(string value,HudColor tint)
        {
            lock(gate)
            {
                if(Callback!=null) throw new InvalidOperationException();
                Text=Limit(value);
                Color=tint;
            }
        }
        public void Reset(int milliseconds)
        {
            if(milliseconds<0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            lock(gate) { duration=milliseconds; started=null; }
        }
        private CancellationTokenRegistration cancellation;
        private int disposed;
        internal bool Active => Volatile.Read(ref disposed)==0 && !Token.IsCancellationRequested;
        internal bool Expired()
        {
            started ??= Stopwatch.GetTimestamp();
            return duration>0 && Stopwatch.GetElapsedTime(started.Value).TotalMilliseconds>=duration;
        }

        internal Registration Register()
        {
            Token.ThrowIfCancellationRequested();
            lock(gate)
            {
                if(registrations.Count(r=>r.Owner==Owner && (r.Text==null)==(Text==null))>=64)
                    throw new InvalidOperationException("Too many active HUD messages or frame callbacks.");
                registrations.Add(this);
            }
            cancellation=Token.UnsafeRegister(static s=>((Registration)s!).Dispose(),this);
            return this;
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0) return;
            lock(gate) registrations.Remove(this);
            cancellation.Unregister();
        }
    }

    internal static IDisposable Listen(ModContext owner,Action<ClientFrame> action) =>
        new Registration(owner,action,null,0,default).Register();

    internal static IHudMessage Show(ModContext owner,string text,int milliseconds,HudColor color)
    {
        if(milliseconds<0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        return new Registration(owner,null,Limit(text),milliseconds,color).Register();
    }

    private static string Limit(string text) => text.Length<=512 ? text : text[..512];

    internal static void Draw(ModContext owner,string text,float x,float y,HudColor color,float scale,HudAlignment align)
    {
        if(owner!=drawing || output==null) throw new InvalidOperationException("Draw inside OnClientFrame.");
        if(!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(scale) || scale<=0 || scale>8)
            throw new ArgumentOutOfRangeException(nameof(scale));
        if(output.Count<256) output.Add(new(Limit(text),x,y,color,scale,align));
    }

    internal static void Tick(long number, SessionInfo info, KeyboardState keys, List<HudText> target,ClientFrame? expected=null,
        PointerSnapshot pointer=default,GuiState? gui=null,List<DrawShape>? geometry=null,
        ImmutableArray<GamepadState> gamepads=default,string textInput="",HudWindow? editor=null)
    {
        target.Clear();
        geometry?.Clear();
        Registration[] snapshot;
        ClientFrame frame;
        lock(gate)
        {
            if(Current is not { } old || number<=old.Number || (expected!=null && !ReferenceEquals(old,expected))) return;
            if(gamepads.IsDefault) gamepads=[];
            if(gui?.Focused==false && !gamepads.IsEmpty)
                gamepads=gamepads.Select(p=>p.Neutral).ToImmutableArray();
            frame=new(number,info,keys,old.Keys)
            {
                Mouse=pointer,PreviousMouse=old.Mouse,ScrollWheel=unchecked(old.ScrollWheel+pointer.WheelDelta),
                Gui=gui ?? GuiState.Unavailable,
                TextInput=editor==null && gui is { Focused:true,Screen:null } ? textInput : "",
                Gamepads=gamepads,PreviousGamepads=old.Gamepads,
                GamepadLastUsed=ClientFrame.LastUsed(gamepads,old,keys,pointer)
            };
            Current=frame;
            if(registrations.Count==0) return;
            snapshot=registrations.ToArray();
        }
        foreach(var item in snapshot)
        {
            if(!item.Active || item.Callback==null) continue;
            drawing=item.Owner;
            output=target;
            shapes=geometry;
            HudCursor.Text=editor!=null && ReferenceEquals(editor,HudCursor.Captured) && item.Callback.Target==editor ? textInput : null;
            try { item.Callback(frame); }
            catch(Exception e)
            {
                item.Dispose();
                item.Owner.Log($"Client callback disabled: {e}");
            }
            finally { HudCursor.Text=null; drawing=null; output=null; shapes=null; }
        }
        int row=0;
        lock(gate)
        {
            for(int index=0;index<registrations.Count;)
            {
                var item=registrations[index++];
                if(!item.Active || item.Text==null) continue;
                if(item.Expired()) { item.Dispose(); index--; continue; }
                if(row<12) target.Add(new(item.Text,32,80+28*row++,item.Color,0.8f));
            }
        }
    }
}
