namespace SE2ML;

/// <summary>A completed local save. BackupId identifies an autosave when supplied by SE2.</summary>
public sealed record WorldSave(WorldInfo World,DateTime SavedAt,string? BackupId);

public sealed partial class ModContext
{
    /// <summary>SE2 has finished saving. Mod state can be written separately to this world's settings.</summary>
    public event Action<WorldSave>? WorldSaved;

    internal void PublishSave(string storageId,DateTime savedAt,string? backupId)
    {
        if(World is not { } world || string.IsNullOrWhiteSpace(storageId) || world.StorageId!=storageId ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } || WorldStopping.IsCancellationRequested)
            return;
        NotifyEach(WorldSaved,new WorldSave(world,savedAt,backupId),"World save");
    }
}
