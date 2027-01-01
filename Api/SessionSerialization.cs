namespace SE2ML;

/// <summary>A completed local save. BackupId identifies an autosave when supplied by SE2.</summary>
public sealed record WorldSave(WorldInfo World,DateTime SavedAt,string? BackupId)
{
    /// <summary>Actual destination, including Save As. World identifies the active settings scope.</summary>
    public string? Destination {get;init;}=World.StorageId;
}

public sealed partial class ModContext
{
    /// <summary>SE2 has finished saving. Mod state can be written separately to this world's settings.</summary>
    public event Action<WorldSave>? WorldSaved;

    internal void PublishSave(string storageId,DateTime savedAt,string? backupId)
    {
        if(World is not { } world || string.IsNullOrWhiteSpace(storageId) || world.StorageId==null ||
            Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } || WorldStopping.IsCancellationRequested)
            return;
        var save=new WorldSave(world,savedAt,backupId){ Destination=storageId };
        try { CommitSaveData(save); }
        catch(Exception ex) { Log($"Save data write failed: {ex.Message}"); }
        Volatile.Write(ref latestSave,save);
        NotifyEach(WorldSaved,save,"World save");
    }
}
