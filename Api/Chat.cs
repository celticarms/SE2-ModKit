namespace SE2ML;

/// <summary>A submitted user line. Suppression is final and applies only to local display and receipt.</summary>
public sealed class ChatSubmission
{
    internal ChatSubmission(string text,ulong senderId) { Text=text; SenderId=senderId; }
    public string Text { get; }
    /// <summary>Local legacy platform ID where available. Zero means unavailable.</summary>
    public ulong SenderId { get; }
    public bool Suppressed { get; private set; }
    public void Suppress() => Suppressed=true;
}

/// <summary>Local messages from mods have a ModId and never impersonate user commands.</summary>
public sealed record ChatLine(string Text,ulong SenderId,string? ModId);

public sealed partial class ModContext
{
    /// <summary>Raised on the client for confirmed local user submissions before display.</summary>
    public event Action<ChatSubmission>? ChatEntered;
    /// <summary>Raised for delivered local chat, including mod-generated chat.</summary>
    public event Action<ChatLine>? ChatReceived;
    public bool IsLocalChatOpen => !WorldStopping.IsCancellationRequested && ChatAccess.IsOpen;

    /// <summary>Queue a local message. No network transport. Returns false on invalid input, overflow or recursion.</summary>
    public bool SendLocalChat(string text) => ChatAccess.QueueFromMod(this,text);

    internal void RaiseChat(ChatSubmission input) => NotifyEach(ChatEntered,input,"Chat entry");
    internal void RaiseChat(ChatLine line) => NotifyEach(ChatReceived,line,"Chat delivery");
}

// The dialog, console and script adapters all feed the same client-frame queue.
// Store cancellation tokens and immutable values only, never mod objects.
internal static class ChatAccess
{
    private sealed record Pending(long World,CancellationToken Lifetime,string Text,string? ModId);
    private static readonly Queue<Pending> pending=new();
    private static object? dialog;
    [ThreadStatic] private static bool delivering;

    internal static bool IsOpen => Volatile.Read(ref dialog)!=null;
    internal static bool BeginDialog(object owner) => Interlocked.CompareExchange(ref dialog,owner,null)==null;
    internal static void EndDialog(object owner) => Interlocked.CompareExchange(ref dialog,null,owner);
    internal static bool HasPending { get { lock(pending) return pending.Count>0; } }
    internal static bool CanOpen(KeyboardState keys,KeyboardState previous,GuiState? screen) =>
        screen is { Focused:true, CursorVisible:false, UIVisible:true, Screen:null, Width:>0, Height:>0 } && !IsOpen &&
        keys.Down(17) && keys.Down(16) && keys.Down(13) && !previous.Down(13);

    internal static string? Validate(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "Enter a message or /command." :
        text.Length>400 || text.Any(char.IsControl) ? "Use one line of up to 400 characters." : null;

    private static string? Queue(ModContext owner,string text,string? mod)
    {
        if(Validate(text) is { } error) return error;
        var token=owner.WorldStopping;
        if(token.IsCancellationRequested || owner.World is not { } world || owner.Frame==null)
            return "Local chat requires a loaded client world.";
        lock(pending)
        {
            if(pending.Count>=64) return "Local chat queue is full.";
            pending.Enqueue(new(world.Id,token,text,mod));
        }
        return null;
    }

    internal static string QueueFromConsole(ModContext owner,string text,CancellationToken command)
    {
        command.ThrowIfCancellationRequested();
        return Queue(owner,text,null) ?? "Queued for local mod chat.";
    }
    internal static bool QueueFromMod(ModContext owner,string text) =>
        !delivering && Queue(owner,text,owner.Id)==null;
    internal static string? QueueFromDialog(ModContext context,string text) => Queue(context,text,null);

    internal static void Clear()
    {
        lock(pending) pending.Clear();
    }

    internal static void Drain(IReadOnlyList<ModContext> active,ulong senderId)
    {
        if(delivering) return;
        delivering=true;
        try
        {
            int budget;
            lock(pending) budget=Math.Min(8,pending.Count);
            while(budget-->0)
            {
                Pending item;
                lock(pending)
                {
                    if(pending.Count==0) break;
                    item=pending.Dequeue();
                }
                bool Live(ModContext context) => !item.Lifetime.IsCancellationRequested &&
                    context.World?.Id==item.World && !context.WorldStopping.IsCancellationRequested;
                if(item.Lifetime.IsCancellationRequested) continue;
                if(item.ModId==null)
                {
                    var input=new ChatSubmission(item.Text,senderId);
                    foreach(var context in active)
                        if(Live(context)) context.RaiseChat(input);
                    if(input.Suppressed) continue;
                }
                var line=new ChatLine(item.Text,item.ModId==null ? senderId : 0,item.ModId);
                foreach(var context in active)
                    if(Live(context)) context.RaiseChat(line);
                foreach(var context in active)
                {
                    if(!Live(context)) continue;
                    try { context.ShowHud((line.ModId ?? "You")+": "+line.Text,5000); break; }
                    catch(InvalidOperationException) { /* Another active context may have HUD capacity. */ }
                    catch(OperationCanceledException) { /* World or mod ended during dispatch. */ }
                }
            }
        }
        finally { delivering=false; }
    }
}
