using System.Collections.Immutable;
namespace SE2ML;

internal sealed class ModHost : IModHost
{
    private static readonly ModHost Instance = new();
    private ModHost() { ScriptWorld.Factory=(api,program,grid,writes,station)=>new GameplayWorld(api,program,grid,writes,station); }
    public string SettingsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SE2ML", "Settings");

    internal static ModContext Create(string id, Action<string> log) => new(id, log) { Host = Instance };

    internal static ModContext Create(string id,Action<string> log,string source,Manifest manifest)
    {
        // A flat DLL never grants file access to its siblings. Its optional data directory has the mod's name.
        var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!,id);
        return new(id,log) { Host=Instance,Package=new(id,id,"SE2ML",manifest.Version)
            { Requirements=manifest.Requires.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase), DirectoryPath=id is "" or "." or ".." ? null : root } };
    }

    public SessionMod[] ActiveMods() => ModManager.Packages();
    public BlockInfo[] GetBlocks() => Bridge.Snapshot();
    public BlockInfo? GetBlock(long id) => Bridge.Find(id);
    public Task<BlockInfo[]> CaptureBlocksAsync(long worldId, Action<string> log) => Bridge.CaptureAsync(worldId, log);
    public string[] LoadedMods() => ModManager.Names();
    public IDisposable? RegisterCommand(ModContext context, string name, string description,
        Func<string[], CancellationToken, Task<string>> handler) =>
        CommandRegistry.Register(context, name, description, handler);
}
