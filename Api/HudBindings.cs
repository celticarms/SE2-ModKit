namespace SE2ML;

public sealed partial class HudWindow
{
    private Action? pending;

    private void Flush() => Interlocked.Exchange(ref pending,null)?.Invoke();

    private T Restore<T>(string name,T fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        try
        {
            if(settings!=null && settings.TryRead<T>(name,out var value) && value!=null) return value;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            api.Log($"Setting read failed: {e.Message}");
        }
        return fallback;
    }

    private Action<T> Bind<T>(string name,T initial,Action<T> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        changed(initial);
        return value=>
        {
            changed(value);
            if(settings==null) return;
            Interlocked.Exchange(ref pending,()=>
            {
                try { settings.Write(name,value); }
                catch(OperationCanceledException) when(lifetime.IsCancellationRequested) { }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {
                    api.Log($"Setting save failed: {e.Message}");
                }
            });
        };
    }

    public HudWindow BindCheckbox(string name,string label,bool fallback,Action<bool> changed)
    {
        var value=Restore(name,fallback);
        return Checkbox(label,value,Bind(name,value,changed));
    }

    public HudWindow BindTextField(string name,string label,string fallback,Action<string> changed)
    {
        var value=Clean(Restore(name,fallback));
        return TextField(label,value,Bind(name,value,changed));
    }

    public HudWindow BindSlider(string name,string label,float min,float max,float fallback,Action<float> changed)
    {
        if(!(max>min) || !float.IsFinite(max-min) || !float.IsFinite(fallback)) throw new ArgumentOutOfRangeException(nameof(max));
        float value=Restore(name,fallback);
        value=Math.Clamp(float.IsFinite(value)?value:fallback,min,max);
        return Slider(label,min,max,value,Bind(name,value,changed));
    }

    public HudWindow BindDropdown(string name,string label,IReadOnlyList<string> options,int fallback,Action<int> changed)
    {
        if(options.Count is <1 or >6 || (uint)fallback>=options.Count) throw new ArgumentOutOfRangeException(nameof(fallback));
        int value=Restore(name,fallback);
        if((uint)value>=options.Count) value=fallback;
        return Dropdown(label,options,value,Bind(name,value,changed));
    }
}
