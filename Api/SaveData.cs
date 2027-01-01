using System.Text.Json;

namespace SE2ML;

public sealed partial class ModContext
{
    private readonly object saveGate=new();
    private Dictionary<string,JsonElement>? staged;
    private const string SnapshotKey="snapshot.v1";

    private ModSettings SnapshotStore(string destination,string? backup=null)
    {
        var scope=session;
        if(Host==null || scope==null || string.IsNullOrWhiteSpace(destination))
            throw new InvalidOperationException("A saved world is required.");
        return new ModSettings(Host.SettingsRoot,Id,destination,"save-data:"+backup,scope.Token,null);
    }

    /// <summary>Stage a serialized value for subsequent successful saves in this session. Unloading discards uncommitted changes.</summary>
    public void StageSaveData<T>(string key,T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var data=JsonSerializer.SerializeToElement(value);
        lock(saveGate)
        {
            var destination=World?.StorageId??throw new InvalidOperationException("Wait for world storage.");
            staged??=SnapshotStore(destination).Read(SnapshotKey,new Dictionary<string,JsonElement>());
            staged[key]=data;
        }
    }

    /// <summary>Read committed data for this world or a completed save of this session. Staged changes are excluded.</summary>
    public T ReadSaveData<T>(string key,T fallback,WorldSave? save=null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock(saveGate)
        {
            if(save!=null && save.World.Id!=World?.Id)throw new InvalidOperationException("Different world.");
            var destination=save?.Destination??World?.StorageId??throw new InvalidOperationException("Wait for world storage.");
            var data=SnapshotStore(destination,save?.BackupId).Read(SnapshotKey,new Dictionary<string,JsonElement>());
            return data.TryGetValue(key,out var item)?item.Deserialize<T>()??fallback:fallback;
        }
    }

    private void CommitSaveData(WorldSave save)
    {
        lock(saveGate)
        {
            if(staged==null || World?.Id!=save.World.Id)return;
            var destination=save.Destination!;
            SnapshotStore(destination).Write(SnapshotKey,staged);
            if(save.BackupId!=null)SnapshotStore(destination,save.BackupId).Write(SnapshotKey,staged);
        }
    }
}
