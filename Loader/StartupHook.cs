using System.Reflection;
using System.Runtime.Loader;
using SE2ML;

// The .NET host looks up this exact type in the global namespace.
internal static class StartupHook
{
    public static void Initialize()
    {
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        if (name is not ("SmokeHost" or "SpaceEngineers2")) return;
        // A startup hook has no deps.json entry in the target process.
        AssemblyLoadContext.Default.LoadFromAssemblyPath(
            Path.Combine(Path.GetDirectoryName(typeof(StartupHook).Assembly.Location)!, "SE2ML.dll"));
        if (name == "SmokeHost")
        {
            LoaderRuntime.Start();
            return;
        }

        // The bootstrap process shares the executable name but never loads Game2.Client.
        AppDomain.CurrentDomain.AssemblyLoad += OnAssembly;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (assembly.GetName().Name == "Game2.Client") Attach();
    }

    private static void OnAssembly(object? sender, AssemblyLoadEventArgs args)
    {
        if (args.LoadedAssembly.GetName().Name == "Game2.Client") Attach();
    }

    private static void Attach()
    {
        AppDomain.CurrentDomain.AssemblyLoad -= OnAssembly;
        LoaderRuntime.Start();
    }
}
