namespace SE2ML;

/// <summary>Optional mod entry point. One instance can see many worlds before it is unloaded.</summary>
public abstract class SE2Mod : IMod
{
    private ModContext? context;

    /// <summary>The current mod's services, available from OnLoad through OnUnload.</summary>
    protected ModContext Api => context ?? throw new InvalidOperationException("The mod is not loaded.");

    /// <summary>Register commands and mod-wide listeners once.</summary>
    protected virtual void OnLoad() { }
    /// <summary>Start world-specific work here. The loader also replays a world when enabling a mod.</summary>
    protected virtual void OnWorldLoaded(WorldInfo world) { }
    /// <summary>The world has stopped. Discard cached block handles and world state.</summary>
    protected virtual void OnWorldUnloaded(WorldInfo world) { }
    /// <summary>Release resources owned by this instance.</summary>
    protected virtual void OnUnload() { }

    void IMod.OnLoad(ModContext api)
    {
        ArgumentNullException.ThrowIfNull(api);
        if(context!=null) throw new InvalidOperationException("This mod instance is already loaded.");
        context=api;
        api.WorldLoaded+=OnWorldLoaded;
        api.WorldUnloaded+=OnWorldUnloaded;
        OnLoad();
    }

    void IMod.OnUnload()
    {
        if(context is not { } api) return;
        api.WorldLoaded-=OnWorldLoaded;
        api.WorldUnloaded-=OnWorldUnloaded;
        try { OnUnload(); }
        finally { context=null; }
    }
}
