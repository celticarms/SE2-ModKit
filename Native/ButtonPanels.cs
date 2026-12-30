using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Activated=Keen.Game2.Simulation.WorldObjects.CubeBlocks.Toolbar.BlockToolbarServerComponent.OnTileActivatedSignal;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // A cockpit or timer can have a toolbar too. The small standalone button has no
    // BlockKind, so use the untranslated UI key as well as the attached server component.
    private static bool IsButtonPanel(CubeBlockDefinition block) => block is PowerableBlockDefinition &&
        (block.BlockKind?.Name.TextId.String is "Button" or "ButtonPanel" ||
            block.UIData is { } ui && ui.Name.TextId.String is "Button" or "ButtonPanel");

    private static ButtonPanelSpec? ButtonSpec(BlockToolbarServerDefinition toolbar,CubeBlockDefinition block) =>
        toolbar is { ToolbarsCount:1, TilesCount:>0 } && IsButtonPanel(block) ? new(toolbar.Guid,toolbar.TilesCount) : null;

    private readonly Dictionary<long,(BlockToolbarServerComponent Toolbar,Action Unsubscribe)> panels=[];
    private bool deliveringButton;

    private void OpenButtons()
    {
        Volatile.Write(ref ButtonAccess.Request,PressButton);
        Volatile.Write(ref EventControllerAccess.Trigger,TriggerController);
        Volatile.Write(ref ControllerSlotAccess.Trigger,TriggerSlot);
    }
    private void ForgetButtons(long id)
    {
        ForgetController(id);
        ForgetToolbar(id);
        if(!panels.Remove(id,out var panel)) return;
        try { panel.Unsubscribe(); } catch(Exception ex) { Report(ex); }
    }
    private void CloseButtons()
    {
        if(EventControllerAccess.Trigger?.Target==this) Volatile.Write(ref EventControllerAccess.Trigger,null);
        if(ControllerSlotAccess.Trigger?.Target==this) Volatile.Write(ref ControllerSlotAccess.Trigger,null);
        foreach(var id in controllers.Keys.ToArray()) ForgetController(id);
        foreach(var id in toolbarListeners.Keys.ToArray()) ForgetToolbar(id);
        pendingSlots.Clear();
        if(ButtonAccess.Request?.Target==this) Volatile.Write(ref ButtonAccess.Request,null);
        foreach(long id in panels.Keys.ToArray()) ForgetButtons(id);
    }

    private static bool Assigned(BlockToolbarServerComponent toolbar,int index) =>
        toolbar.Tiles.Count==1 && (uint)index<(uint)toolbar.Tiles[0].Count &&
        toolbar.Tiles[0][index] is not (null or EmptyToolbarTile);

    private Func<DeviceInfo> ButtonPanelReader(CubeBlockComponent block,long id,BlockToolbarServerComponent toolbar,Func<DeviceKind,DeviceInfo> read)
    {
        var entity=block.Entity;
        void Pressed(Entity sender,int toolbarIndex,ToolbarSelection tile,bool success,bool hasReference,bool hasAction)
        {
            if(closed || sender!=entity || toolbarIndex!=toolbar.ToolbarIndex || tile.ToolbarIndexIndex!=0 ||
                (uint)tile.TileIndex>=(uint)toolbar.Definition.TilesCount || !panels.ContainsKey(id)) return;
            var press=new ButtonPress(id,tile.TileIndex,success,hasReference,hasAction);
            bool previous=deliveringButton;
            deliveringButton=true;
            try { ModManager.Dispatch(context=>context.Publish(press)); }
            finally { deliveringButton=previous; }
        }
        ForgetButtons(id);
        Activated.Subscribe(entity,Pressed);
        panels[id]=(toolbar,()=>Activated.Unsubscribe(entity,Pressed));
        ButtonPanelReading? last=null;
        bool warned=false;
        return () =>
        {
            int count=toolbar.Definition.TilesCount;
            // Keep stable snapshots comparable for terminal change notifications.
            if(toolbar.Definition.ToolbarsCount!=1 || toolbar.Tiles.Count!=1 || toolbar.Tiles[0].Count!=count)
                return read(DeviceKind.ButtonPanel);
            bool[]? assigned=null;
            string?[]? labels=null;
            for(int i=0;i<count;i++)
            {
                bool bound=Assigned(toolbar,i);
                string? text=null;
                // A tile may reference an unavailable block or UI provider.
                if(bound)
                    try { text=toolbar.Tiles[0][i]?.GetLabel(); }
                    catch(Exception ex) { if(!warned) { warned=true; Report(ex); } }
                if(last==null || last.Assigned.Length!=count || last.Assigned[i]!=bound || last.GetLabel(i)!=text)
                {
                    assigned??=last?.Assigned.Length==count ? last.Assigned.ToArray() : new bool[count];
                    labels??=last?.Labels.Length==count ? last.Labels.ToArray() : new string?[count];
                    assigned[i]=bound;
                    labels[i]=text;
                }
            }
            if(assigned!=null) last=new([..assigned]) { Labels=[..labels!] };
            return read(DeviceKind.ButtonPanel) with { Buttons=last };
        };
    }

    private async Task<bool> PressButton(long id,long viewer,int index,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || deliveringButton ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
            !powered.TryGetValue(id,out var block) || block.IsDestroyed || !block.Working ||
            !panels.TryGetValue(id,out var panel) || !Assigned(panel.Toolbar,index)) return false;
        panel.Toolbar.ActivateTile(new ToolbarSelection(0,index));
        return true;
    }
}
