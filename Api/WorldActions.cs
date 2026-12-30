namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Impulse at the centre of mass, capped by the caller's maximum velocity change in m/s.</summary>
    public Task<bool> NudgeGridAsync(long gridId,WorldPoint deltaVelocity,double maxDelta=1,CancellationToken token=default)
    {
        if(!double.IsFinite(maxDelta) || maxDelta<=0) throw new ArgumentOutOfRangeException(nameof(maxDelta));
        var body=GetGrid(gridId)?.Physics;
        if(body is not { Motion:RigidBodyMotion.Dynamic,HasBody:true } ||
            (body.TotalMass??body.Mass) is not float mass || !float.IsFinite(mass) || mass<=0)
            return Task.FromResult(false);
        var impulse=VelocityImpulse(deltaVelocity,mass,maxDelta);
        if(impulse==default) return Task.FromResult(false);
        return ApplyGridForceAsync(new(gridId,GridForceKind.WorldImpulse,impulse),token);
    }

    public Task<bool> BrakeGridAsync(long gridId,double maxDelta=1,CancellationToken token=default)
    {
        if(GetGrid(gridId)?.Physics is not {} body) return Task.FromResult(false);
        var v=body.LinearVelocity;
        return NudgeGridAsync(gridId,new(-v.X,-v.Y,-v.Z),maxDelta,token);
    }

    internal static WorldPoint VelocityImpulse(WorldPoint delta,double mass,double cap)
    {
        var speed=Math.Sqrt(delta.X*delta.X+delta.Y*delta.Y+delta.Z*delta.Z);
        if(!double.IsFinite(speed)) throw new ArgumentOutOfRangeException(nameof(delta));
        if(speed==0) return default;
        var scale=mass*Math.Min(1,cap/speed);
        return new(delta.X*scale,delta.Y*scale,delta.Z*scale);
    }

    /// <summary>Display a hotkey button at the current native interaction hit. Does not consume game input.</summary>
    public IDisposable WorldAction(string label,KeyChord shortcut,Func<Block,bool> visible,Action<Block> pressed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(visible);
        ArgumentNullException.ThrowIfNull(pressed);
        if(shortcut.Key is <1 or >255 or 27 or 119) throw new ArgumentOutOfRangeException(nameof(shortcut));
        return this.AddHud(ui=>
        {
            var frame=ui.Frame;
            if(!frame.Gui.Focused || frame.Gui.ChatOpen || frame.Gui.TerminalOpen || HudCursor.Owner!=null ||
                Interaction is not { CanActivate:true } selected || Block(selected.BlockId) is not {} block ||
                frame.Session.Camera is not {} camera || !visible(block)) return;
            var point=selected.Hit??GetEntity(block.Id)?.Position;
            if(point==null || !camera.TryProject(point.Value,out var pixel) || camera.Width<=0 || camera.Height<=0) return;
            float x=pixel.X*frame.Gui.Width/camera.Width;
            float y=pixel.Y*frame.Gui.Height/camera.Height;
            if(frame.Gui.Width<244 || frame.Gui.Height<60) return;
            var box=new HudRect(Math.Clamp(x-118,4,frame.Gui.Width-240),Math.Clamp(y+32,4,frame.Gui.Height-48),236,44);
            ui.Icon(new(x,y),HudIcon.Target,new(94,229,205));
            if((ui.Button(box,label) || shortcut.Pressed(frame)) && block.Exists && Interaction==selected)
                pressed(block);
        });
    }
}
