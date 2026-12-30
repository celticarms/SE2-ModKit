using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Client.GameSystems.Interaction;
using Keen.Game2.Client.WorldObjects.Shared;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Replications.InProcess;

namespace SE2ML.Native;

// Client and server entities are distinct. Pass only the paired block ID across scenes.
internal static class InteractionPairs
{
    internal sealed record Key(long Id);
    internal static readonly ConditionalWeakTable<Entity,Key> Server=new();
}

public sealed partial class ClientObserver
{
    private static readonly FieldInfo? currentUse=UseField<UseAction>("_useAction");
    private static readonly FieldInfo? interactorDefinition=UseField<InteractorEntityComponentDefinition>("_definition");
    private static FieldInfo? UseField<T>(string name)
    {
        var field=typeof(InteractorEntityComponent).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic);
        return field?.FieldType==typeof(T) ? field : null;
    }

    private bool useWarning,usingPoint;
    private UseAction? lastUse;
    private long selection;
    private long? InteractionBlockId(Entity? target)
    {
        if(target==null) return null;
        var provider=Session.SessionComponents.FirstOrDefault<IInProcessReplicationPairingProvider>();
        return provider?.GetPairedObject(target) is { } paired &&
            InteractionPairs.Server.TryGetValue(paired,out var key) ? key.Id : null;
    }

    private static InteractionAction ScreenAction(PlayerKeybindsInputHandlerDefinition.IScreenSelection? screen) =>
        screen switch
        {
            null=>InteractionAction.None,
            PlayerKeybindsInputHandlerDefinition.GridScreenSelection grid when grid.Panel.ToString()=="Inventory"
                =>InteractionAction.OpenInventory,
            _=>InteractionAction.OpenTerminal
        };
    private static InteractionMarker CaptureMarker(UseAction use)
    {
        var dummy=use.ModelDummy;
        var m=dummy.GetMatrix();
        var kind=dummy.Type?.DebugNameShort;
        var marker=new ModelMarker(string.IsNullOrEmpty(dummy.Name) ? kind ?? use.GetType().Name : dummy.Name,kind,
            new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,
                m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44));
        if(use is UseTerminalAction terminal)
            return new(marker,ScreenAction(terminal.Definition.PrimaryScreen),ScreenAction(terminal.Definition.SecondaryScreen));
        var action=use is UseToggleDoorAction or UsePowerableAction or UsePilotableAction or UseToolbarSlotAction
            or UseRespawnPointAction or UseStatModifierAction ? InteractionAction.Manipulate : InteractionAction.None;
        return new(marker,action,InteractionAction.None);
    }

    private SessionInfo WithInteraction(SessionInfo info)
    {
        info=info with { Interaction=null,InteractedBlockId=null,InteractionDistance=null };
        try
        {
            if(gui?.Interacted is { } opened) info=info with { InteractedBlockId=InteractionBlockId(opened) };
            if(characterBody==null || info.Character is not { IsAlive:true } character ||
                Part<InteractorEntityComponent>(characterBody) is not { } controller ||
                interactorDefinition?.GetValue(controller) is not InteractorEntityComponentDefinition def ||
                !(def.InteractionDistanceMax>0)) { lastUse=null; return info; }
            info=info with { InteractionDistance=def.InteractionDistanceMax };
            if(!controller.UseActionAvailable || currentUse?.GetValue(controller) is not UseAction use ||
                use.ModelDummy==null || InteractionBlockId(use.Entity) is not long id)
            {
                lastUse=null;
                return info;
            }
            if(!ReferenceEquals(lastUse,use)) { lastUse=use; selection++; }
            WorldPoint? point=null,normal=null;
            if(Part<InteractedEntityProviderComponent>(characterBody) is { } hit && hit.InteractedEntity==use.Entity)
            {
                if(hit.InteractionPoint is { } p) point=new(p.X,p.Y,p.Z);
                if(hit.InteractionNormal is { } n) normal=new(n.X,n.Y,n.Z);
            }
            var marker=CaptureMarker(use);
            var target=new InteractionTarget(id,character.EntityId,marker,use.CanActivate &&
                gui?.GameplayInput==true && (marker.Primary!=InteractionAction.None || marker.Secondary!=InteractionAction.None),
                def.InteractionDistanceMax,point,normal) { Selection=selection };
            return info with { Interaction=target };
        }
        catch(Exception ex)
        {
            lastUse=null;
            if(!useWarning) LoaderRuntime.Log($"Interaction sample unavailable: {ex.Message}");
            useWarning=true;
            return info;
        }
    }

    private async Task<bool> Interact(InteractionTarget expected,InteractionAction action,long viewer,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || usingPoint || characterBody==null ||
            gui?.GameplayInput!=true || ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,
                IsDedicated:false,Character:{ IsAlive:true } player } session || session.LocalPlayerId!=viewer ||
            player.IdentityId!=viewer || player.EntityId!=expected.CharacterId || session.Interaction!=expected ||
            !OwnershipAccess.CanEdit(expected.BlockId) || selection!=expected.Selection ||
            Part<InteractorEntityComponent>(characterBody) is not { UseActionAvailable:true } controller ||
            currentUse?.GetValue(controller) is not UseAction live || live!=lastUse || !live.CanActivate ||
            InteractionBlockId(live.Entity)!=expected.BlockId || CaptureMarker(live)!=expected.Point) return false;
        usingPoint=true;
        try
        {
            if(action==expected.Point.Primary)
            {
                live.InteractPrimaryStart();
                live.InteractPrimaryStop();
            }
            else if(action==expected.Point.Secondary)
            {
                live.InteractSecondaryStart();
                live.InteractSecondaryStop();
            }
            else return false;
            return true;
        }
        finally { usingPoint=false; }
    }
}
