using Keen.Game2.Simulation.GameSystems.Saves;
using Keen.VRage.Library.Filesystem.StorageManagers;

namespace SE2ML.Native;

// Both a manual save and an autosave can trigger the client interface. No polling
// and no mutation of the native archive, which has already been written at this point.
public sealed partial class ClientObserver : IWorldSaveTracker
{
    void IWorldSaveTracker.OnSessionStarted(ContainerId containerId,BackupId? backupId) =>
        SaveStorage(containerId);

    void IWorldSaveTracker.OnSaveCompleted(ContainerId containerId,BackupId? backupId,DateTime savedAt)
    {
        if(SaveStorage(containerId) is not { } key) return;
        ModManager.Dispatch(context=>context.PublishSave(key,savedAt,backupId?.ToString()));
    }

    private string? SaveStorage(ContainerId containerId)
    {
        if(closed || Session.IsUnloading ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false }) return null;
        var key=containerId.ToString();
        if(string.IsNullOrWhiteSpace(key)) return null;
        ModManager.AttachStorage(key);
        return key;
    }
}
