namespace SE2ML;

public enum NoticeKind { Info, Success, Warning, Error }
public sealed record NativeTerminalState(string? Page,long? BlockId);
public readonly record struct KeyChord(int Key,bool Ctrl=false,bool Shift=false,bool Alt=false)
{
    public bool Pressed(ClientFrame frame)
    {
        bool Modifier(int generic,int left) => frame.Keys.Down(generic) || frame.Keys.Down(left) || frame.Keys.Down(left+1);
        return frame.Pressed(Key) && Ctrl==Modifier(17,162) && Shift==Modifier(16,160) && Alt==Modifier(18,164);
    }
}

public sealed partial class ModContext
{
    internal static Func<CancellationToken,Task<bool>>? NativeTerminal;
    public Task<bool> OpenCharacterTerminalAsync() =>
        NativeTerminal?.Invoke(WorldStopping) ?? Task.FromResult(false);

    public IHudMessage ShowNotification(string message,NoticeKind kind=NoticeKind.Info,int milliseconds=3000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return ShowHud($"[{Id}] {message}",milliseconds,kind switch
        {
            NoticeKind.Success=>new HudColor(95,230,207),
            NoticeKind.Warning=>new HudColor(255,193,97),
            NoticeKind.Error=>new HudColor(255,115,110),
            _=>HudColor.White
        });
    }

    /// <summary>Observe a virtual-key chord once per press during focused gameplay.</summary>
    public IDisposable RegisterKeybinding(KeyChord chord,Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if(chord.Key is <1 or >255) throw new ArgumentOutOfRangeException(nameof(chord));
        return OnClientFrame(f=>
        {
            if(f.Gui.Focused && f.Gui.HudVisible() && !f.Gui.ChatOpen && !f.Gui.TerminalOpen &&
               HudCursor.Owner==null && HudCursor.Captured==null && chord.Pressed(f)) action();
        });
    }

    /// <summary>Observe native terminal opens, tab changes and closure (null).</summary>
    public IDisposable OnNativeTerminalChanged(Action<NativeTerminalState?> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        NativeTerminalState? previous=null;
        return OnClientFrame(f=>
        {
            NativeTerminalState? next=f.Gui.TerminalOpen ? new(f.Gui.TerminalPage,f.Session.InteractedBlockId) : null;
            if(next!=previous) changed(previous=next);
        });
    }

    /// <summary>Invoke a local command while the native terminal is focused. HUD windows resume after closing it.</summary>
    public IDisposable RegisterTerminalShortcut(KeyChord chord,Action<NativeTerminalState> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if(chord.Key is <1 or >255 || !(chord.Ctrl || chord.Alt)) throw new ArgumentException("Use Ctrl or Alt with a virtual key.",nameof(chord));
        return OnClientFrame(f=>
        {
            if(f.Gui is { Focused:true,TerminalOpen:true,ChatOpen:false,UIVisible:true } && chord.Pressed(f))
                action(new(f.Gui.TerminalPage,f.Session.InteractedBlockId));
        });
    }
}

public readonly partial struct HudCanvas
{
    public bool Tooltip(HudRect target,string message)
    {
        var pointer=Frame.Mouse;
        if(!Frame.Gui.Focused || !Frame.Gui.CursorVisible || !target.Contains(pointer.X,pointer.Y) || string.IsNullOrWhiteSpace(message)) return false;
        string text=HudWindow.Short(message,40);
        float width=Math.Min(Frame.Gui.Width,26+text.Length*13);
        float left=Math.Clamp(pointer.X+16,0,Math.Max(0,Frame.Gui.Width-width));
        float top=pointer.Y+58<Frame.Gui.Height ? pointer.Y+16 : Math.Max(0,pointer.Y-48);
        Panel(new(left,top,width,38),new(95,230,207));
        Label(new(left+12,top+7),text,HudColor.White,.55f);
        return true;
    }
}
