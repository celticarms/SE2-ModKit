using System.Collections.Immutable;
using Keen.Game2.Client.GameSystems.CameraSystems.Modes;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.WorldObjects.Spectators;
using Keen.VRage.Core.Input;
using Keen.VRage.Input;
using Keen.VRage.Render.EngineComponents;

namespace SE2ML.Native;

public sealed partial class ClientObserver
{
    private readonly Dictionary<IInputDevice,(int Slot,long Connection)> pads=new(ReferenceEqualityComparer.Instance);
    private long nextPad;
    private bool padWarning,controllerWarning,distanceWarning;

    private ImmutableArray<GamepadState> ReadPads(InputDeviceManager manager)
    {
        try
        {
            var devices=manager.Gamepads.ToArray();
            if(devices.Length==0) { pads.Clear(); return []; }
            foreach(var old in pads.Keys.ToArray())
                if(!devices.Contains(old,ReferenceEqualityComparer.Instance)) pads.Remove(old);
            var result=ImmutableArray.CreateBuilder<GamepadState>(devices.Length);
            foreach(var device in devices)
            {
                if(!pads.TryGetValue(device,out var index))
                {
                    int slot=0;
                    while(pads.Values.Any(x=>x.Slot==slot)) slot++;
                    pads[device]=index=(slot,++nextPad);
                }
                result.Add(ClientIO.ReadPad(device,index.Slot,index.Connection));
            }
            result.Sort(static (a,b)=>a.Slot.CompareTo(b.Slot));
            return result.MoveToImmutable();
        }
        catch(Exception ex)
        {
            if(!padWarning) LoaderRuntime.Log($"Gamepad sample unavailable: {ex.Message}");
            padWarning=true;
            return [];
        }
    }

    private SessionInfo WithCameraController(SessionInfo info,ClientPlayersSessionComponent? players,CameraInfo? old)
    {
        if(info.Camera is not { } view) return info;
        float? far=null;
        CameraControlInfo? state=null;
        try
        {
            var distance=RenderEngineComponent.Instance.RenderContracts.GetSettings().RenderingDistanceSettings.FarPlane;
            if(float.IsFinite(distance) && distance>view.NearPlane) far=distance;
        }
        catch(Exception ex)
        {
            if(!distanceWarning) LoaderRuntime.Log($"Camera rendering distance unavailable: {ex.Message}");
            distanceWarning=true;
        }
        try
        {
            if(players?.LocalPlayerController is { CameraSystem:{ } system } player &&
                system.ActiveCameraController is { } active && system.ObservedEntity is { } target)
            {
                if(Part<SpectatorComponent>(target) is { } spectator)
                {
                    var mode=spectator.LockMode switch
                    {
                        SpectatorLockMode.Orbit=>CameraControlMode.SpectatorOrbit,
                        SpectatorLockMode.Follow=>CameraControlMode.SpectatorFollow,
                        _=>CameraControlMode.Spectator
                    };
                    var settings=spectator.AdvancedSettings;
                    state=new(mode,null,spectator.IsControlled,null,settings.MaxLinearSpeed,settings.AngularSpeed);
                }
                else if(Part<FreeMoveCameraComponent>(active)!=null)
                    state=new(CameraControlMode.Spectator,null,target==player.GetTopObservableEntity());
                else
                {
                    var third=Part<ThirdPersonCameraComponent>(active);
                    bool local=target==player.GetTopObservableEntity();
                    long? id=local && info.Character?.SeatBlockId is long seat ? seat :
                        target==characterBody ? info.Character?.EntityId : null;
                    if(third!=null || Part<FirstPersonCameraComponent>(active)!=null)
                        state=new(third is { InFirstPerson:false } ? CameraControlMode.ThirdPerson :
                            CameraControlMode.FirstPerson,id,local,third?.TargetDistance);
                }
            }
        }
        catch(Exception ex)
        {
            if(!controllerWarning) LoaderRuntime.Log($"Camera control information limited: {ex.Message}");
            controllerWarning=true;
        }
        return info with { Camera=view with { Controller=state,FarPlane=far,
            PreviousPosition=old==null ? null : new(old.World.M41,old.World.M42,old.World.M43) } };
    }
}
