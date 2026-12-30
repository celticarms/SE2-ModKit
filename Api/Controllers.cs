using System.Collections.Immutable;

namespace SE2ML;

[Flags]
public enum GamepadButtons : ushort
{
    None=0, Left=1, Right=2, Up=4, Down=8, A=16, B=32, X=64, Y=128,
    LeftShoulder=256, RightShoulder=512, View=1024, Menu=2048, LeftStick=4096, RightStick=8192
}

/// <summary>SE2 analog values after device dead zones. Stick Y is positive up and each trigger spans 0 to 1.
/// Slot is stable until disconnect. ConnectionId distinguishes devices reusing a slot in this session.</summary>
public readonly record struct GamepadState(int Slot,long ConnectionId,string Name,GamepadButtons Buttons,
    float LeftX,float LeftY,float RightX,float RightY,float LeftTrigger,float RightTrigger)
{
    public bool Down(GamepadButtons button) => button!=0 && (Buttons&button)==button;
    internal bool Actuated => Buttons!=0 || MathF.Abs(LeftX)>.1f || MathF.Abs(LeftY)>.1f ||
        MathF.Abs(RightX)>.1f || MathF.Abs(RightY)>.1f || LeftTrigger>.1f || RightTrigger>.1f;
    internal GamepadState Neutral => new(Slot,ConnectionId,Name,0,0,0,0,0,0,0);
}

public sealed partial record ClientFrame
{
    public ImmutableArray<GamepadState> Gamepads { get; init; }=[];
    public ImmutableArray<GamepadState> PreviousGamepads { get; init; }=[];
    public bool GamepadLastUsed { get; init; }
    public GamepadState? GetGamepad(int slot=0,bool previous=false)
    {
        foreach(var pad in previous ? PreviousGamepads : Gamepads)
            if(pad.Slot==slot) return pad;
        return null;
    }

    internal static bool LastUsed(ImmutableArray<GamepadState> pads,ClientFrame old,KeyboardState keys,PointerSnapshot pointer)
    {
        if(pads.IsDefaultOrEmpty) return false;
        foreach(var pad in pads)
            if(pad.Actuated && pad!=old.GetGamepad(pad.Slot)) return true;
        if(keys!=default && keys!=old.Keys || pointer.DeltaX!=0 || pointer.DeltaY!=0 || pointer.WheelDelta!=0 ||
            (pointer.Buttons & ~old.Mouse.Buttons)!=0) return false;
        return old.GamepadLastUsed;
    }
}

public enum CameraControlMode { FirstPerson, ThirdPerson, Spectator, SpectatorFollow, SpectatorOrbit }
/// <summary>Observed client view. EntityId is populated for a recognized local character or cockpit.
/// TargetDistance is in metres. The two spectator speeds are the configured advanced settings.</summary>
public sealed record CameraControlInfo(CameraControlMode Mode,long? EntityId,bool Controlled,
    float? TargetDistance=null,float? LinearSpeed=null,float? AngularSpeed=null)
{
    public bool Spectator => Mode is CameraControlMode.Spectator or CameraControlMode.SpectatorFollow or CameraControlMode.SpectatorOrbit;
}
