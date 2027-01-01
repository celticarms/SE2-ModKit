using Keen.Game2.Client.UI.TerminalScreen;
using Keen.VRage.Core;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.Screens;

namespace SE2ML.Native;

// Keep the UI objects inside the native assembly. Mods see strings and scalar snapshots.
internal sealed partial class ClientGui : IDisposable
{
    private readonly IScreenManager? screens;
    private readonly IPlatformWindows? windows;
    private readonly List<Tracked> tracked=[];
    private bool closed;

    internal ClientGui(IScreenManager? screens)
    {
        this.screens=screens;
        Market.Window=TradeScreenAsync;
        windows=Singleton<VRageCore>.Instance.Engine.FirstOrDefault<IPlatformWindows>();
        if(screens!=null) screens.OnScreenOpened+=Open;
    }

    private sealed class Tracked(ClientGui owner,ScreenView screen)
    {
        internal readonly ScreenView Screen=screen;
        internal readonly string Name=screen.ScreenViewName;
        internal bool Visible=true;
        private readonly TerminalScreenViewModel? terminal=(screen as TerminalScreen)?.ViewModel;
        private TerminalDock? dock;
        internal Entity? Interacted=>terminal?.Interacted;
        internal volatile string? Page;
        internal void Start()
        {
            Screen.OnStateChanged+=Changed;
            if(terminal!=null) terminal.OnSelectedScreenChanged+=PageChanged;
            PageChanged();
            if(Screen is TerminalScreen view) dock=new(view);
        }
        private void PageChanged() => Page=terminal?.SelectedSubScreen?.Id.Name;
        private void Changed(ScreenLifetimeState state)
        {
            lock(owner.tracked)
            {
                Visible=state==ScreenLifetimeState.Open;
                if(state==ScreenLifetimeState.Closed) { Stop(); owner.tracked.Remove(this); }
            }
        }
        internal void Stop()
        {
            dock?.Dispose();
            dock=null;
            Screen.OnStateChanged-=Changed;
            if(terminal!=null) terminal.OnSelectedScreenChanged-=PageChanged;
        }
    }

    private void Open(ScreenView view)
    {
        try
        {
            // Passive HUD layers reopen above CharacterHUDScreen after terminal dismissal.
            if(view.ScreenViewName=="ToolbarScreen" || view is Keen.Game2.Client.UI.Shared.Mission.MissionScreen
                or Keen.Game2.Client.UI.Shared.Mission.OnboardingTooltipsScreen
                or Keen.Game2.Client.UI.Shared.SystemNotification.NotificationsScreen
                or Keen.Game2.Client.UI.HUD.Notifications.Fanfare.FanfareScreen
                or Keen.Game2.Client.UI.HUD.Notifications.HUDNotificationsScreen
                or Keen.Game2.Client.UI.HUD.Reticle.ReticleScreen
                or Keen.Game2.Client.UI.HUD.HitMarker.HitMarkerScreen) return;
            if(!view.CanHaveFocus && view is not TerminalScreen) return;
            lock(tracked)
            {
                if(closed) return;
                var prior=tracked.Find(v=>ReferenceEquals(v.Screen,view));
                if(prior!=null) { tracked.Remove(prior); prior.Visible=true; tracked.Add(prior); return; }
                var item=new Tracked(this,view);
                tracked.Add(item);
                item.Start();
            }
        }
        catch(Exception e) { LoaderRuntime.Log($"GUI screen observation failed: {e.Message}"); }
    }

    internal Entity? Interacted
    {
        get { lock(tracked) return closed ? null : tracked.LastOrDefault(item=>item.Visible)?.Interacted; }
    }

    internal bool GameplayInput
    {
        get
        {
            lock(tracked) return !closed && screens!=null && windows?.Window?.IsActive==true &&
                !tracked.Any(item=>item.Visible);
        }
    }

    internal bool TracksVisibility => screens!=null;

    internal GuiState Snapshot()
    {
        var window=windows?.Window;
        var size=window?.ClientSize ?? default;
        lock(tracked)
        {
            var top=tracked.LastOrDefault(s=>s.Visible);
            return new(window?.IsActive ?? true,window?.ShowCursor ?? false,screens?.UIVisible ?? false,
                top?.Name,top?.Page,size.X,size.Y) { TerminalOpen=top?.Screen is TerminalScreen };
        }
    }

    public void Dispose()
    {
        if(Market.Window==TradeScreenAsync)Market.Window=null;
        if(screens!=null) screens.OnScreenOpened-=Open;
        lock(tracked)
        {
            closed=true;
            foreach(var entry in tracked) entry.Stop();
            tracked.Clear();
        }
    }
}
