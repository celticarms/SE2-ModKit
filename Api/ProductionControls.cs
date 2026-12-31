namespace SE2ML;

/// <summary>Exclusive native cursor for the production panel. Escape releases it.</summary>
public sealed class ProductionControls : IDisposable
{
    private readonly HudWindow window;
    private IDisposable? draw;
    internal ProductionControls(ModContext api)
    {
        window=new(api,"production-controls","Production"){CursorOnly=true};
    }
    internal void Attach(IDisposable subscription)=>draw=subscription;
    public bool DwellEnabled { get; set; }
    public bool IsOpen=>window.IsOpen;
    public bool HasCursor=>window.HasCursor;
    public bool TryOpen()=>window.TryOpen();
    public void Close()=>window.Close();
    public void Dispose()
    {
        Interlocked.Exchange(ref draw,null)?.Dispose();
        window.Dispose();
    }
}

public sealed partial class ModContext
{
    /// <summary>Open on user request. Optional dwell activation requires holding over a button for one second.</summary>
    public ProductionControls CreateProductionControls(Func<ProductionReport?> sample,Func<bool> paused,Action<bool> pause,
        bool dwell=false)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(paused);
        ArgumentNullException.ThrowIfNull(pause);
        var controls=new ProductionControls(this){DwellEnabled=dwell};
        try
        {
            controls.Attach(Dashboard(sample,paused,pause,controls));
            return controls;
        }
        catch { controls.Dispose();throw; }
    }
}
