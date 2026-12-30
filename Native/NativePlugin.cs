using Keen.VRage.Core.Plugins;

namespace SE2ML.Native;

// Only this assembly references the installed game. Mods keep using SE2ML.dll.
public sealed class NativePlugin : IPlugin, IDisposable
{
    public NativePlugin(PluginHost host)
    {
        LoaderRuntime.Log("Native PluginHost constructed SE2ML");
        host.OnBeforeProjectsLoaded += _ => LoaderRuntime.Log("Native projects callback");
        host.OnBeforeEngineInstantiated += builder =>
        {
            LoaderRuntime.Log("Native engine callback");
            if (builder == null) return; // Dispatch-only probe.
            try
            {
                builder.Add<SessionRegistration>();
                LoaderRuntime.Log("Native configurator queued");
            }
            catch (Exception error) { LoaderRuntime.Log($"Configurator registration failed: {error}"); }
        };
        LoaderRuntime.Start(native: true);
    }

    public void Dispose()
    {
        ModManager.Shutdown();
        LoaderRuntime.StopManager();
        LoaderRuntime.Log("Native plugin disposed");
    }
}
