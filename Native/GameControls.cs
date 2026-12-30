using System.Collections.Frozen;
using System.Collections.Immutable;
using Keen.VRage.Core;
using Keen.VRage.Core.Input;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Input.EngineComponents;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private GameInputProcessorComponent? processor;
    private ActionControlMapping? knownMapping;
    private readonly GameControlTracker tracker=new();
    private readonly GameplayInputOverlay overlay=new();
    private volatile bool overlayFailed;
    private bool controlWarning;
    private long retryControls;
    private FrozenDictionary<string,GameControlInfo> controlDefinitions=FrozenDictionary<string,GameControlInfo>.Empty;

    // Observe action dispatch after SE2 has resolved contexts, conflicts, and user rebindings.
    private void OnGameAction(ActionMapping mapped,ControlActivation activation)
    {
        try
        {
            var name=mapped.Action.Name.String;
            if(string.IsNullOrEmpty(name) || mapped.Control==null) return;
            bool down=activation is ControlActivation.Start or ControlActivation.ValueChange;
            float value=mapped.Control is InputControl<float> analog ? analog.Value : 1f;
            lock(tracker)
                if(!closed && processor!=null && !(down && overlay.Contains(name)))
                    tracker.Set(name,mapped.Control,down,value);
        }
        catch(Exception ex) { ControlError(ex); }
    }

    private void ControlError(Exception ex)
    {
        if(!controlWarning) LoaderRuntime.Log($"Action input unavailable: {ex.Message}");
        controlWarning=true;
    }

    private void ReleaseGameControls()
    {
        lock(tracker)
        {
            if(processor!=null)
            {
                try { ReleaseCursor(); } catch(Exception ex) { ControlError(ex); }
                processor.ActionDispatched-=OnGameAction;
                processor.BeforeControlsDispatched-=BeforeControls;
                try { overlay.Clear(processor); }
                catch(Exception ex) { ControlError(ex); }
            }
            processor=null;
            knownMapping=null;
            controlDefinitions=FrozenDictionary<string,GameControlInfo>.Empty;
            tracker.Clear();
        }
    }

    // Update SE2's context stack on the input processor thread, including after a mod was stopped
    // by a worker. A non-capturing context handles only named gameplay actions, never physical keys.
    private void BeforeControls(ListReader<(ActionMapping,ControlActivation)> _)
    {
        lock(tracker)
        {
            if(processor==null || closed || overlayFailed) return;
            try
            {
                var requested=ClientAccess.Current?.GameplayRestrictions;
                if(requested==null || requested.Count==0 || Volatile.Read(ref chatDialog)!=null || gui?.GameplayInput!=true)
                    overlay.Clear(processor);
                else overlay.Apply(processor,requested);
            }
            catch(Exception ex)
            {
                overlayFailed=true;
                try { overlay.Clear(processor); }
                catch(Exception cleanup) { ControlError(cleanup); }
                LoaderRuntime.Log($"Input restrictions disabled: {ex.Message}");
            }
        }
    }

    private static GameBinding Binding(InputControl control)
    {
        KeyModifiers modifiers=KeyModifiers.None;
        int? key=null;
        var mouse=MouseButtons.None;
        int main=0;
        var inputs=control.Inputs;
        string label;
        try { label=control.GuiString; }
        catch(Exception) { label=control.DebugString; }
        if(inputs.IsDefaultOrEmpty) return new(label,null,MouseButtons.None,KeyModifiers.None);
        foreach(var id in inputs)
        {
            if(id.GenericClass==GenericDeviceClass.Keyboard && id.Type==InputType.Digital)
            {
                var modifier=id.Index switch
                {
                    16 or 160 or 161=>KeyModifiers.Shift,
                    17 or 162 or 163=>KeyModifiers.Control,
                    18 or 164 or 165=>KeyModifiers.Alt,
                    _=>KeyModifiers.None
                };
                if(modifier!=KeyModifiers.None && inputs.Length>1)
                {
                    modifiers|=modifier;
                    continue;
                }
                key=id.Index;
            }
            else if(id==MouseInputs.Left.Id) mouse=MouseButtons.Left;
            else if(id==MouseInputs.Right.Id) mouse=MouseButtons.Right;
            else if(id==MouseInputs.Middle.Id) mouse=MouseButtons.Middle;
            else if(id==MouseInputs.Button4.Id) mouse=MouseButtons.X1;
            else if(id==MouseInputs.Button5.Id) mouse=MouseButtons.X2;
            main++;
        }
        // Keep SE2's display label even if an axis or composite control cannot fit a single key slot.
        return new(label,main==1 ? key : null,main==1 ? mouse : MouseButtons.None,modifiers);
    }

    private SessionInfo WithGameControls(SessionInfo info,bool focused)
    {
        try
        {
            if(processor==null)
            {
                if(Environment.TickCount64<retryControls) return info;
                retryControls=Environment.TickCount64+2000;
                processor=Session.ExternalServices.TryGet<IInputActionProcessor>() as GameInputProcessorComponent ??
                    Singleton<VRageCore>.Instance.Engine.FirstOrDefault<GameInputProcessorComponent>();
                if(processor==null) return info;
                processor.ActionDispatched+=OnGameAction;
                processor.BeforeControlsDispatched+=BeforeControls;
            }
            var mapping=processor.Mapping;
            if(knownMapping is not { } prior || !mapping.Equals(prior))
            {
                var definitions=new Dictionary<string,GameControlInfo>(StringComparer.Ordinal);
                var duplicates=new HashSet<string>(StringComparer.Ordinal);
                foreach(var pair in mapping.ControlsPerAction)
                {
                    var name=pair.Key.Name.String;
                    if(string.IsNullOrEmpty(name) || duplicates.Contains(name)) continue;
                    if(definitions.Remove(name)) { duplicates.Add(name); continue; }
                    var bindings=pair.Value.Select(Binding).ToImmutableArray();
                    definitions.Add(name,new(pair.Key.Guid,name,pair.Key.DisplayName.TextId.String,bindings));
                }
                controlDefinitions=definitions.ToFrozenDictionary(StringComparer.Ordinal);
                lock(tracker) tracker.Clear();
                knownMapping=mapping;
                LoaderRuntime.Log($"Live game controls: {definitions.Count} actions.");
            }
            InputRestrictions? restrictions=null;
            if(!overlayFailed && gui?.TracksVisibility==true &&
                info is { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long player })
                restrictions=info.Restrictions?.Player==player ? info.Restrictions : new(player);
            lock(tracker) return info with
            {
                GameControls=controlDefinitions, ControlStates=tracker.Sample(focused), Restrictions=restrictions
            };
        }
        catch(Exception ex)
        {
            ControlError(ex);
            ReleaseGameControls();
            retryControls=Environment.TickCount64+2000;
            return info with { GameControls=controlDefinitions,ControlStates=FrozenDictionary<string,GameControlState>.Empty,
                Restrictions=null };
        }
    }
}

internal sealed class GameplayInputOverlay
{
    private InputContext? context;
    private ActionControlMapping? mapping;
    private FrozenSet<string> requested=FrozenSet<string>.Empty;
    internal bool Contains(string action) => context!=null && requested.Contains(action);

    internal void Clear(GameInputProcessorComponent processor)
    {
        if(context is { IsActive:true }) processor.DeactivateContext(context);
        context=null;
        mapping=null;
        requested=FrozenSet<string>.Empty;
    }

    internal void Apply(GameInputProcessorComponent processor,FrozenSet<string> actions)
    {
        var current=processor.Mapping;
        if(ReferenceEquals(actions,requested) && mapping is { } prior && current.Equals(prior)) return;
        Clear(processor);
        var targets=current.ControlsPerAction.Select(pair=>pair.Key)
            .Where(a=>actions.Contains(a.Name.String))
            .GroupBy(a=>a.Name.String,StringComparer.Ordinal)
            .Where(group=>group.Count()==1).Select(group=>group.First())
            .Where(a=>a.ExpectedInputType is InputType.Digital or InputType.Analog)
            .ToArray();
        mapping=current;
        requested=actions;
        if(targets.Length==0) return;
        // In GameInputLayers, PlayerKeybinds is above Interactor and character tools and below UI.
        context=new(new InputContextDefinition("PlayerKeybinds",false,targets));
        foreach(var action in targets)
        {
            if(action.ExpectedInputType==InputType.Digital)
                context.SetHandler<bool>(action,static (_,_)=>{},ControlActivationFlags.All);
            else context.SetHandler<float>(action,static (_,_)=>{},ControlActivationFlags.All);
        }
        processor.ActivateContext(context);
    }
}
