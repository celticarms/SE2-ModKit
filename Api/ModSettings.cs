using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SE2ML;

public sealed class ModSettings
{
    private readonly string directory;
    private readonly CancellationToken lifetime;
    private readonly Func<bool>? valid;
    private static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal ModSettings(string root, string owner, string world, string? block, CancellationToken lifetime, Func<bool>? valid)
    {
        directory = Path.Combine(root, Key(owner.ToUpperInvariant()), Key(world), block == null ? "world" : Key(block));
        this.lifetime = lifetime;
        this.valid = valid;
    }

    private string FileFor(string name)
    {
        lifetime.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (valid != null && !valid()) throw new InvalidOperationException("Block is gone or its location is ambiguous.");
        return Path.Combine(directory, Key(name) + ".json");
    }

    public T Read<T>(string name, T fallback)
    {
        var path = FileFor(name);
        if (!File.Exists(path)) return fallback;
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? fallback;
    }

    public bool TryRead<T>(string name,out T? value)
    {
        var path=FileFor(name);
        value=default;
        if(!File.Exists(path)) return false;
        try { value=JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)); return true; }
        catch(JsonException) { return false; }
    }

    public bool Remove(string name)
    {
        var path=FileFor(name);
        if(!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public void Write<T>(string name, T value)
    {
        var path = FileFor(name);
        var data = JsonSerializer.SerializeToUtf8Bytes(value);
        Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            lifetime.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public void Delete(string name) => Remove(name);
}

public sealed partial class ModContext
{
    public ModSettings Settings => SettingsFor(null);

    internal ModSettings SettingsFor(BlockInfo? block)
    {
        var scope = session;
        if (Host == null || scope == null || string.IsNullOrWhiteSpace(scope.World.StorageId))
            throw new InvalidOperationException("Settings require a saved world.");
        string? location = null;
        Func<bool>? valid = null;
        if (block != null)
        {
            if (string.IsNullOrWhiteSpace(block.GridName) || block.Properties == null)
                throw new InvalidOperationException("Block requires a named grid and a grid position.");
            var cell = block.Properties.Min;
            location = FormattableString.Invariant($"{block.GridName}|{cell.X},{cell.Y},{cell.Z}|{block.DefinitionId:N}");
            valid = () => GetBlock(block.Id) != null && GetBlocks().Count(b => b.GridName == block.GridName &&
                b.DefinitionId == block.DefinitionId && b.Properties?.Min == cell) == 1;
        }
        return new(Host.SettingsRoot, Id, scope.World.StorageId, location, scope.Token, valid);
    }
}
