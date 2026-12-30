using System.Collections.Frozen;
using System.Collections.Immutable;

namespace SE2ML;

[Flags]
public enum KeyModifiers { None=0, Control=1, Shift=2, Alt=4 }

/// <summary>Current SE2 control. Key and Mouse identify single inputs with optional keyboard modifiers.</summary>
public sealed record GameBinding(string Label,int? Key,MouseButtons Mouse,KeyModifiers Modifiers);
public sealed record GameControlInfo(Guid Id,string Name,string DisplayKey,ImmutableArray<GameBinding> Bindings);
public readonly record struct GameControlState(bool Down,bool Pressed,bool Released,float Value);

public sealed partial record SessionInfo
{
    public FrozenDictionary<string,GameControlInfo> GameControls { get; init; }=FrozenDictionary<string,GameControlInfo>.Empty;
    public FrozenDictionary<string,GameControlState> ControlStates { get; init; }=FrozenDictionary<string,GameControlState>.Empty;
    internal InputRestrictions? Restrictions { get; init; }
}

public sealed partial class ModContext
{
    public FrozenDictionary<string,GameControlInfo> GameControls =>
        Session?.GameControls ?? FrozenDictionary<string,GameControlInfo>.Empty;
    public GameControlState GetControlState(string action) =>
        Frame is { } frame && !frame.IsControlRestricted(action) ? frame.Session.ControlStates.GetValueOrDefault(action) : default;

    /// <summary>Request or release this mod's restriction on a mapped SE2 gameplay action.
    /// Only the local single-player identity is supported. Restrictions pause in UI, spectator and seated modes.</summary>
    public bool TrySetInputRestricted(string action,bool restricted,long playerId=0)
    {
        var token=JobStopping;
        if(token.IsCancellationRequested || Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,
            LocalPlayerId:long local,Restrictions:{ } input } session || input.Player!=local ||
            (playerId is not (0 or -1) && playerId!=local) || !InputRestrictions.Allowed(action) ||
            (restricted && !session.GameControls.ContainsKey(action))) return false;
        return input.Set(token,action,restricted);
    }

    /// <summary>Whether any active mod has requested this restriction, including while temporarily suspended.</summary>
    public bool IsInputRestricted(string action) =>
        !JobStopping.IsCancellationRequested && Session?.Restrictions?.Requested.Contains(action)==true;
}

// One owner per mod/world lifetime. Cancellation never calls into the game from the cancelling thread.
internal sealed class InputRestrictions(long player)
{
    internal long Player { get; }=player;
    private readonly Dictionary<CancellationToken,HashSet<string>> owners=[];
    private volatile FrozenSet<string> requested=FrozenSet<string>.Empty;
    internal FrozenSet<string> Requested=>requested;

    // Explicit list. Never accept menu, cancel, chat or arbitrary action names supplied by ports.
    internal static bool Allowed(string name) => name is
        "InteractPrimary" or "ToolPrimaryAction" or "ToolSecondaryAction" or "ReloadGunTool" or
        "MoveForward" or "MoveBack" or "MoveLeft" or "MoveRight" or "Jump" or "Crouch" or
        "RollLeft" or "RollRight" or "BoostMode" or "ToggleWalk" or "ToggleHeadLights" or
        "RotateBlockPitchPositive" or "RotateBlockPitchNegative" or "RotateBlockYawPositive" or
        "RotateBlockYawNegative" or "RotateBlockRollPositive" or "RotateBlockRollNegative";

    private void Publish()
    {
        var next=owners.Values.SelectMany(x=>x).ToFrozenSet(StringComparer.Ordinal);
        // Keep the active native context when only the owners of a restriction changed.
        if(!requested.SetEquals(next)) requested=next;
    }
    private void Release(CancellationToken token)
    {
        lock(owners) if(owners.Remove(token)) Publish();
    }

    internal bool Set(CancellationToken owner,string name,bool restricted)
    {
        lock(owners)
        {
            if(owner.IsCancellationRequested) return false;
            if(!owners.TryGetValue(owner,out var actions))
            {
                if(!restricted) return true;
                owners.Add(owner,actions=new(StringComparer.Ordinal));
                owner.UnsafeRegister(static (state,token)=>((InputRestrictions)state!).Release(token),this);
                if(owner.IsCancellationRequested) return false;
            }
            if(restricted ? actions.Add(name) : actions.Remove(name)) Publish();
            return true;
        }
    }
}

// Aggregate dispatched controls, preserving a quick tap and overlapping alternative bindings.
internal sealed class GameControlTracker
{
    private sealed class ActionState
    {
        internal readonly Dictionary<object,float> Active=new(ReferenceEqualityComparer.Instance);
        internal bool Pressed,Released;
    }

    private readonly Dictionary<string,ActionState> actions=new(StringComparer.Ordinal);
    internal void Set(string name,object control,bool down,float value)
    {
        if(!actions.TryGetValue(name,out var action))
        {
            if(!down) return;
            actions[name]=action=new();
        }
        if(down)
        {
            if(action.Active.Count==0) action.Pressed=true;
            action.Active[control]=value;
        }
        else if(action.Active.Remove(control) && action.Active.Count==0) action.Released=true;
    }

    internal void Clear() => actions.Clear();

    internal FrozenDictionary<string,GameControlState> Sample(bool focused)
    {
        if(actions.Count==0) return FrozenDictionary<string,GameControlState>.Empty;
        var states=new Dictionary<string,GameControlState>(actions.Count,StringComparer.Ordinal);
        foreach(var (name,action) in actions)
        {
            if(!focused)
            {
                if(action.Active.Count!=0) action.Released=true;
                action.Active.Clear();
                action.Pressed=false;
            }
            float value=0;
            foreach(var v in action.Active.Values) if(Math.Abs(v)>Math.Abs(value)) value=v;
            states[name]=new(action.Active.Count!=0,action.Pressed,action.Released,value);
            action.Pressed=action.Released=false;
            if(action.Active.Count==0) actions.Remove(name);
        }
        return states.ToFrozenDictionary(StringComparer.Ordinal);
    }
}

/// <summary>Movement along right/up/back, roll right, and pitch/yaw control deltas for a client frame.</summary>
public readonly record struct FlightInput(float Right,float Up,float Back,float Roll,float Pitch,float Yaw);

public sealed partial record ClientFrame
{
    // InteractPrimary also exits a cockpit. Require a positively identified on-foot or jetpack character.
    internal FrozenSet<string> GameplayRestrictions =>
        Gui is { Focused:true,CursorVisible:false,Screen:null } &&
        Session is { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long local,Restrictions:{ } input,
            Character:{ Motion:CharacterMotion.Ground or CharacterMotion.Crouching or CharacterMotion.Jetpack,
                SeatBlockId:null,IsAlive:not false } body } && local==body.IdentityId && local==input.Player &&
        Session.Camera?.Controller?.Spectator!=true ? input.Requested : FrozenSet<string>.Empty;

    /// <summary>Whether this action is restricted during local gameplay. Raw key and mouse polling stay available.</summary>
    public bool IsControlRestricted(string action) => GameplayRestrictions.Contains(action);

    public FlightInput GetFlightInput(Func<string,bool>? enabled=null)
    {
        if(!Gui.Focused || Gui.CursorVisible || Gui.Screen!=null) return default;
        var restricted=GameplayRestrictions;
        bool Enabled(string name) => !restricted.Contains(name) && enabled?.Invoke(name)!=false;
        float Read(string name)
        {
            if(!Enabled(name)) return 0;
            var action=Session.ControlStates.GetValueOrDefault(name);
            return action.Down ? Math.Clamp(action.Value,0,1) : 0;
        }
        var pad=GamepadLastUsed ? GetGamepad() : null;
        float right=Read("MoveRight")-Read("MoveLeft"),back=Read("MoveBack")-Read("MoveForward");
        if(pad is { } stick)
        {
            // Only fill axes which weren't already resolved by SE2's action dispatcher.
            if(right==0 && Enabled(stick.LeftX>0?"MoveRight":"MoveLeft")) right=stick.LeftX;
            if(back==0 && Enabled(stick.LeftY>0?"MoveForward":"MoveBack")) back=-stick.LeftY;
        }
        return new(right,Read("Jump")-Read("Crouch"),back,Read("RollRight")-Read("RollLeft"),
            pad is { } p ? -p.RightY*.15f : Mouse.DeltaY*.075f,
            pad is { } q ? q.RightX*.15f : Mouse.DeltaX*.075f);
    }
}
