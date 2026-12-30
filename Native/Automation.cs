using System.Collections.Immutable;
using System.Reflection;
using Keen.VRage.Core.Game.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.GameSystems.Parameters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Weapons;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // The grid's public LockedTarget may differ from each gun's own aim. Read only
    // the turret's references, and retain an unknown state on incompatible versions.
    private static readonly FieldInfo? turretTarget=TurretField<WeakEntityReference>("_target");
    private static readonly FieldInfo? turretBlock=TurretField<WeakComponentReference<FunctionalBlockComponent>>("_targetBlock");
    private static readonly FieldInfo? turretAligned=TurretField<bool?>("_syncedIsAligned");
    private static FieldInfo? TurretField<T>(string name)
    {
        var field=typeof(AutoTargetingComponent).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance);
        return field?.FieldType==typeof(T) ? field : null;
    }
    private TurretReading ReadTurret(AutoTargetingComponent turret)
    {
        var result=new TurretReading(turret.IsPowered,turret.IsControlling);
        try
        {
            if(turretTarget?.GetValue(turret) is not WeakEntityReference reference) return result;
            if(reference.Entity is not { } target) return result with { HasTarget=false,Aligned=false };
            result=result with { HasTarget=true,Aligned=turretAligned?.GetValue(turret) as bool? };
            if(target.TryGet<CubeGridComponent>() is { } grid)
            {
                if(turretBlock?.GetValue(turret) is WeakComponentReference<FunctionalBlockComponent> selected &&
                    selected.Component is { } part && part.Grid==grid && ids.TryGetValue(part,out var subId))
                    return result with { TargetEntityId=subId };
                if(grids.TryGetValue(grid,out var key) && entityGrids.ContainsKey(key.Id))
                    return result with { TargetEntityId=-key.Id };
            }
            foreach(var component in target.Components)
                if(component is CubeBlockComponent block && ids.TryGetValue(block,out var id))
                    return result with { TargetEntityId=id };
        }
        catch(Exception ex) { Report(ex); }
        return result;
    }
    private static TurretLimits? ReadTurretSpec(EntityCompositeDefinition composite)
    {
        var options=composite.Definitions.OfType<AutoTargetingDefinition>().Take(2).ToArray();
        if(options.Length!=1) return null;
        var settings=options[0];
        return new(settings.MaxEngagementRange,settings.MinElevation,settings.MaxElevation,settings.AzimuthSpeedRad,
            settings.ElevationSpeedRad,settings.IdleAngleChangeTime>TimeSpan.Zero && settings.IdleSpeedReduction>0);
    }
    private readonly Dictionary<long,(BlockToolbarServerComponent? Yes,BlockToolbarServerComponent? No,Action Close)> controllers=[];
    private bool triggering;
    private void ForgetController(long id)
    {
        if(controllers.Remove(id,out var controller))
            try { controller.Close(); } catch(Exception e) { Report(e); }
    }
    private void DispatchController(long id,int branch)
    {
        if(triggering || !controllers.ContainsKey(id) || closed) return;
        triggering=true;
        try { ModManager.Dispatch(c=>c.Publish(new EventControllerAction(id,branch))); }
        finally { triggering=false; }
    }
    private Func<DeviceInfo> ReadController(CubeBlockComponent block,long id,EventControllerServerComponent source,
        EventControllerStateComponent? state,Func<DeviceKind,DeviceInfo> read)
    {
        var entity=block.Entity;
        void Changed(Entity sender,in bool? result)
        {
            if(sender==entity && result.HasValue) DispatchController(id,result.Value ? 0 : 1);
        }
        var yes=entity.TryGet<BlockToolbarServerComponent>(StringId.Get("WhenTrueToolbar"));
        var no=entity.TryGet<BlockToolbarServerComponent>(StringId.Get("WhenFalseToolbar"));
        ForgetController(id);
        if(state!=null) EventControllerStateComponent.LastResultProperty.Subscribe(entity,Changed);
        controllers[id]=(yes,no,()=>{ if(state!=null) EventControllerStateComponent.LastResultProperty.Unsubscribe(entity,Changed); });
        ImmutableArray<long> last=[];
        return ()=>
        {
            var condition=source.Condition;
            if(condition==null) return read(DeviceKind.EventController);
            var value=condition.Value;
            float? threshold=value.Type switch
            {
                ParameterValue.ValueType.Bool=>value.BoolValue ? 1 : 0,
                ParameterValue.ValueType.Int=>value.IntValue,
                ParameterValue.ValueType.Float=>value.FloatValue,
                _=>null
            };
            var selected=ImmutableArray.CreateBuilder<long>();
            foreach(var selection in source.SelectedBlocks)
                if(selection.Valid && selection.Block is { } target)
                    foreach(var part in target.Components)
                        if(part is CubeBlockComponent cube && ids.TryGetValue(cube,out var key)) selected.Add(key);
            if(!selected.SequenceEqual(last)) last=selected.ToImmutable();
            var row=new EventControllerReading(source.ParameterType?.Type?.Name,(EventComparison)condition.Mode,
                threshold,source.ControllerMode==EventControllerServerComponent.ControllerConditionMode.And,
                state?.LastResult,last);
            return read(DeviceKind.EventController) with { EventController=row };
        };
    }
    private async Task<bool> TriggerController(long id,long viewer,int branch,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed || branch is not (0 or 1)) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || triggering ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
            !powered.TryGetValue(id,out var block) || block.IsDestroyed || !block.Working ||
            !controllers.TryGetValue(id,out var controller)) return false;
        var toolbar=branch==0 ? controller.Yes : controller.No;
        if(toolbar==null || !toolbar.Tiles.Any(page=>page.Any(tile=>tile is
            Keen.Game2.Simulation.GameSystems.Toolbars.Actions.ToolbarActionTile { Reference.Valid:true,Action.Valid:true }))) return false;
        triggering=true;
        try { toolbar.ActivateAllActions(); }
        finally { triggering=false; }
        DispatchController(id,branch);
        return true;
    }
}
