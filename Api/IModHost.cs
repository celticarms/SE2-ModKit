namespace SE2ML;

// Services supplied by the host when it creates a mod context.
internal interface IModHost
{
    string SettingsRoot { get; }
    BlockInfo[] GetBlocks();
    BlockInfo? GetBlock(long id);
    Task<BlockInfo[]> CaptureBlocksAsync(long worldId, Action<string> log);
    string[] LoadedMods();
    SessionMod[] ActiveMods() => LoadedMods().Select(id=>new SessionMod(id,id,"SE2ML")).ToArray();
    IDisposable? RegisterCommand(ModContext context, string name, string description,
        Func<string[], CancellationToken, Task<string>> handler);
}
