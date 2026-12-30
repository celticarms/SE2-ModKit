using Keen.Game2.Client.UI.Options;
using Keen.VRage.Audio.Options;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Localization;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Options;

namespace SE2ML.Native;

internal static class ClientOptions
{
    // Read the engine's live options. Never create a part or write SE2's settings files.
    internal static ClientConfiguration Read(ClientConfiguration previous)
    {
        var engine=Singleton<VRageCore>.Instance.Engine;
        var options=engine.FirstOrDefault<IOptions>();
        var size=engine.FirstOrDefault<IPlatformWindows>()?.Window?.ClientSize;
        var locale=options?.TryGetPart<LocalizationOptionsPart>()?.PreferredCulture.String;
        var gui=options?.TryGetPart<GUIOptions>();
        var render=options?.TryGetPart<RenderOptionsPart2>();
        var sound=options?.TryGetPart<AudioOptionsPart>();
        var sensitivity=options?.TryGetPart<Keen.VRage.Input.InputOptions>()?.Sensitivity;
        float? Bus(string name) => sound?.BusVolumes?.TryGetValue(name,out var gain)==true ? gain : null;
        return new()
        {
            ScreenWidth=size?.X is >0 ? size.Value.X : previous.ScreenWidth,
            ScreenHeight=size?.Y is >0 ? size.Value.Y : previous.ScreenHeight,
            Culture=string.IsNullOrWhiteSpace(locale) ? null : locale,
            FieldOfView=render?.FieldOfView,
            MouseSensitivity=sensitivity is >=0f and <=float.MaxValue ? sensitivity : null,
            TextureQuality=render?.Texture.ToString(),
            ArmorBevel=render==null ? null : render.ArmorBevel==RenderOptions.ArmorBevel.Enabled,
            UIBackgroundOpacity=gui?.UIBackgroundOpacity,
            HideCrosshairWithUI=gui?.HideCrosshairWithUI,
            SoundEffectsVolume=Bus("bus:/SFX"),
            MusicVolume=Bus("bus:/Music")
        };
    }
}

public sealed partial class ClientObserver
{
    private long nextOptionsRead;
    private bool optionsWarning;
    private ClientConfiguration ReadOptions(ClientConfiguration current,GuiState? screen,CameraInfo? camera)
    {
        long now=Environment.TickCount64;
        if(now>=nextOptionsRead)
        {
            nextOptionsRead=now+1000;
            try { current=ClientOptions.Read(current); }
            catch(Exception ex)
            {
                if(!optionsWarning) LoaderRuntime.Log($"Client options unavailable: {ex.Message}");
                optionsWarning=true;
            }
        }
        int? width=screen?.Width is >0 ? screen.Width : camera?.Width ?? current.ScreenWidth;
        int? height=screen?.Height is >0 ? screen.Height : camera?.Height ?? current.ScreenHeight;
        bool? visible=gui?.TracksVisibility==true ? screen?.UIVisible : null;
        if(width==current.ScreenWidth && height==current.ScreenHeight && visible==current.UIVisible) return current;
        return current with { ScreenWidth=width,ScreenHeight=height,UIVisible=visible };
    }
}
