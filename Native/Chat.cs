using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Library.Dialogs;
using Keen.Game2.Client.UI.Library.Dialogs.TextInputDialog;
using Keen.VRage.Core;
using Keen.VRage.Core.Services;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

// This game build exposes text dialogs, but no player chat transport. Only a
// confirmed entry from our own dialog is submitted. Cancelled drafts stay in SE2.
public sealed partial class ClientObserver
{
    private IObservableDisposable? chatDialog;
    private bool chatWarning;
    private ulong? chatSender;

    private ulong LocalChatSender()
    {
        if(chatSender is { } known) return known;
        var id=ReadPlatformId(Session);
        if(id!=0) chatSender=id;
        return id;
    }

    internal static ulong ReadPlatformId(Keen.VRage.Core.Game.Systems.Session session)
    {
        try
        {
            var service=session.ExternalServices.TryGet<IGameService>() ??
                Singleton<VRageCore>.Instance.Engine.FirstOrDefault<IGameService>();
            if(ulong.TryParse(service?.LegacySpaceEngineersUserId,out var sender)) return sender;
        }
        catch(Exception) { /* Offline sessions may not expose a legacy user ID. */ }
        return 0;
    }

    private void UpdateChat(KeyboardState keys,KeyboardState previous,GuiState? screen)
    {
        try
        {
            bool open=ChatAccess.CanOpen(keys,previous,screen);
            if(!open && !ChatAccess.HasPending) return;
            var active=ModManager.Contexts();
            if(ChatAccess.HasPending) ChatAccess.Drain(active,LocalChatSender());
            if(!open || active.FirstOrDefault(m=>!m.WorldStopping.IsCancellationRequested) is not { } owner) return;
            var ui=Session.SessionComponents.TryGet<SessionInGameUISessionComponent>();
            var definition=Singleton<DefinitionManager>.Instance.GetConfiguration<DialogsConfiguration>()?.NumericInputDialog;
            if(ui==null || definition==null)
            {
                owner.ShowHud("Local chat unavailable here. Use F8 and chat <message>.",4000);
                return;
            }

            // Use the built-in single-line dialog layout with localized buttons and
            // an empty body. TextInputDialogViewModel accepts ordinary string input.
            var prompt=new TextInputDialogViewModel(definition,"",true)
            {
                TitleOverride="SE2ML local chat  /  Message or command",
                ConfirmAction=text=>
                {
                    if(closed || owner.WorldStopping.IsCancellationRequested) return;
                    if(ChatAccess.QueueFromDialog(owner,text) is { } error)
                    {
                        try { owner.ShowHud(error,4000); }
                        catch(Exception) { /* The notification service may have stopped. */ }
                    }
                },
                CancelAction=_=>{},
                EscapeAction=_=>{}
            };
            if(!ChatAccess.BeginDialog(this)) return;
            try
            {
                var handle=ui.ShowDialog(prompt);
                chatDialog=handle;
                handle.OnDisposed+=ChatClosed;
            }
            catch { ChatAccess.EndDialog(this); throw; }
        }
        catch(Exception ex)
        {
            if(!chatWarning)
                LoaderRuntime.Log($"Local chat error. Console input remains available with F8 chat: {ex}");
            chatWarning=true;
        }
    }

    private void ChatClosed(IObservableDisposable handle)
    {
        handle.OnDisposed-=ChatClosed;
        if(Interlocked.CompareExchange(ref chatDialog,null,handle)==handle) ChatAccess.EndDialog(this);
    }

    private void CloseChat()
    {
        ChatAccess.Clear();
        ChatAccess.EndDialog(this);
        var handle=Interlocked.Exchange(ref chatDialog,null);
        if(handle==null) return;
        try
        {
            handle.OnDisposed-=ChatClosed;
            handle.Dispose();
        }
        catch(Exception ex) { LoaderRuntime.Log($"Local chat dialog close failed: {ex.Message}"); }
    }
}
