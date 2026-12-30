using Keen.VRage.Core.Platform;
using Keen.VRage.Input;

namespace SE2ML.Native;

internal sealed partial class ClientGui
{
    internal IPlatformWindow? Window => windows?.Window;
    internal bool CanEdit
    {
        get
        {
            lock(tracked)
                return !closed && windows?.Window?.IsActive==true && screens?.UIVisible==true &&
                    (tracked.LastOrDefault(s=>s.Visible)?.Name is not string name ||
                     name.EndsWith("HUDScreen",StringComparison.OrdinalIgnoreCase));
        }
    }
}

public sealed partial class ClientObserver
{
    private InputContext? windowContext;
    private IPlatformWindow? cursorWindow;
    private bool wasCaptured,wasVisible;

    private void ReleaseCursor()
    {
        HudCursor.Captured=null;
        var window=cursorWindow;
        cursorWindow=null;
        try
        {
            if(windowContext is { IsActive:true }) processor?.DeactivateContext(windowContext);
        }
        finally
        {
            windowContext=null;
            if(window!=null)
            {
                window.CaptureCursor=wasCaptured;
                window.ShowCursor=wasVisible;
                LoaderRuntime.Log("HUD cursor released.");
            }
        }
    }

    // Use an unnamed context so opening an editor never replaces a game-owned layer.
    private void UpdateCursor()
    {
        lock(tracker)
        {
            var owner=Volatile.Read(ref HudCursor.Owner);
            try
            {
                if(owner==null || processor==null || gui?.CanEdit!=true ||
                    gui.Window is not { } window || Volatile.Read(ref chatDialog)!=null)
                {
                    if(windowContext!=null) ReleaseCursor();
                    return;
                }
                if(windowContext==null)
                {
                    wasVisible=window.ShowCursor;
                    wasCaptured=window.CaptureCursor;
                    cursorWindow=window;
                    windowContext=new(new InputContextDefinition(null,true,Array.Empty<InputActionDefinition>()));
                    processor.ActivateContext(windowContext);
                    LoaderRuntime.Log("HUD cursor acquired.");
                }
                if(window.CaptureCursor) window.CaptureCursor=false;
                if(!window.ShowCursor) window.ShowCursor=true;
                HudCursor.Captured=owner;
            }
            catch(Exception ex)
            {
                owner?.Close();
                try { ReleaseCursor(); } catch(Exception cleanup) { ControlError(cleanup); }
                LoaderRuntime.Log($"HUD cursor unavailable: {ex.Message}");
            }
        }
    }
}
