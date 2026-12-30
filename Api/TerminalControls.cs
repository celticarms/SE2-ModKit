namespace SE2ML;

public sealed partial class ModContext
{
    public TerminalControls Terminal { get; } = new();
}

internal sealed record ControlInfo(Guid Id, string Label, string Kind, int Min, int Max);
internal sealed record ControlBinding(ControlInfo Info, Func<Block, bool>? Visible, Func<Block, int>? Read,
    Func<Block, int, CancellationToken, Task> Apply);

public sealed partial class TerminalControls
{
    private readonly Dictionary<Guid,(string Label,Action Click)> globalButtons=[];
    /// <summary>Add a native drawer button available without a targeted block. Runs on a worker.</summary>
    public void GlobalButton(string label,Action click)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(click);
        lock(globalButtons) globalButtons.Add(Guid.NewGuid(),(label,click));
    }

    internal (Guid Id,string Label)[] GlobalButtons()
    {
        lock(globalButtons) return globalButtons.Select(pair=>(pair.Key,pair.Value.Label)).ToArray();
    }

    internal void ClickGlobal(Guid id)
    {
        Action click;
        lock(globalButtons) click=globalButtons[id].Click;
        click();
    }

    private readonly List<ControlBinding> controls = [];
    internal ControlBinding[] Snapshot() { lock (controls) return controls.ToArray(); }

    public void Button(string label, Func<Block, CancellationToken, Task> click, Func<Block, bool>? visible = null)
    {
        ArgumentNullException.ThrowIfNull(click);
        Add(label, "button", 0, 0, visible, null, (block, _, token) => click(block, token));
    }

    public void Toggle(string label, Func<Block, bool> read, Func<Block, bool, CancellationToken, Task> change,
        Func<Block, bool>? visible = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(change);
        Add(label, "toggle", 0, 1, visible, b => read(b) ? 1 : 0, (b, v, t) => change(b, v != 0, t));
    }

    public void Slider(string label, int min, int max, Func<Block, int> read,
        Func<Block, int, CancellationToken, Task> change, Func<Block, bool>? visible = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (max <= min || (long)max - min > 1000000) throw new ArgumentOutOfRangeException(nameof(max));
        Add(label, "slider", min, max, visible, read, change);
    }

    private void Add(string label, string kind, int min, int max, Func<Block, bool>? visible,
        Func<Block, int>? read, Func<Block, int, CancellationToken, Task> apply)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(apply);
        lock (controls)
            controls.Add(new(new(Guid.NewGuid(), label, kind, min, max), visible, read, apply));
    }
}
