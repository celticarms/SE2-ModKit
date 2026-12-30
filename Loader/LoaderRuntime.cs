using System.Reflection;

namespace SE2ML;

internal static class LoaderRuntime
{
    private static readonly object Gate = new();
    private static readonly string Root = Path.GetDirectoryName(typeof(LoaderRuntime).Assembly.Location)!;
    internal static void Log(string message)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(Path.Combine(Root, "SE2ML.log"),
                    $"{DateTime.UtcNow:O} pid={Environment.ProcessId} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static int started;

    internal static void Start(bool native = false)
    {
        var host = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        try
        {
            Log($"Starting {host} on {Environment.Version}");
            var folder = Directory.CreateDirectory(Path.Combine(Root, "Mods"));
            ModManager.Start(folder);
            Log($"Loaded {ModManager.Names().Length} mod(s)");
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => Observe(e.LoadedAssembly);
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) Observe(assembly);
            if (!native && host == "SpaceEngineers2")
                Bridge.Install(Log, ModManager.Transition);
        }
        catch (Exception ex) { Log($"Loader failed: {ex}"); }
    }

    internal static void PublishSession(BlockInfo[]? snapshot, Action<int,long>? bind = null, string? storageId = null,
        Action? beforeLoaded = null)
    {
        var world = Bridge.SetSession(snapshot,bind);
        if (world == null) return;
        // The whole index must be bound before a mod can inspect other endpoints on first load.
        if (snapshot != null) beforeLoaded?.Invoke();
        ModManager.Transition(world with { StorageId = storageId }, snapshot != null);
    }

    internal static void PublishBlock(BlockInfo block, bool added)
    {
        ModManager.Publish(block,added);
    }

    private static void Observe(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        if (name is not ("Game2.Game" or "Game2.Simulation" or "Game2.Client" or "SmokeHost")) return;
        ModManager.Observe(name);
    }
}
