using System.Collections.Immutable;

namespace SE2ML;

public enum TerminalKind { Button, Toggle, Slider, Text, Choice, List, Label, Separator }
public readonly record struct TerminalChoice(string Key,string Label);
public sealed record TerminalEdit(int Value=0,string? Text=null,ImmutableArray<int> Selected=default);
public sealed record TerminalField(string Id,string Label,TerminalKind Kind,int Min=0,int Max=0,int Value=0)
{
    public string? Tooltip { get; init; }
    public string? Text { get; init; }
    public ImmutableArray<TerminalChoice> Choices { get; init; }=[];
    public ImmutableArray<int> Selected { get; init; }=[];
    public double? SliderMin { get; init; }
    public double? SliderMax { get; init; }
    public bool Logarithmic { get; init; }
    public double SliderValue(int position)
    {
        if(SliderMin is not { } low || SliderMax is not { } high || Max<=Min) return position;
        double t=(position-Min)/(double)(Max-Min);
        return Logarithmic ? low*Math.Pow(high/low,t) : low+t*(high-low);
    }
    public bool Multiple { get; init; }
    public bool Enabled { get; init; }=true;
    public int Rows { get; init; }=4;
}

public sealed record TerminalWidget(TerminalField Field, Action<TerminalEdit>? Write=null);

public sealed partial class TerminalControls
{
    private readonly List<Panel> panels=[];
    private static long revision;
    internal static long Revision => Interlocked.Read(ref revision);
    public void Refresh() => Interlocked.Increment(ref revision);


    /// <summary>Build a panel per block, under the optional synchronization lock. Callbacks run on the terminal worker.</summary>
    public IDisposable RegisterPanel(Func<Block,IReadOnlyList<TerminalWidget>> build,object? sync=null)
    {
        ArgumentNullException.ThrowIfNull(build);
        var panel=new Panel(this,build,sync ?? new object());
        lock(panels) panels.Add(panel);
        return panel;
    }

    public IDisposable RegisterTab(string title,Func<Block,IReadOnlyList<TerminalWidget>> build,object? sync=null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(build);
        if(title.Length>32 || title.Any(char.IsControl)) throw new ArgumentException("Use a short printable tab name.");
        var panel=new Panel(this,build,sync??new object()) { Tab=title };
        lock(panels) panels.Add(panel);
        return panel;
    }

    internal Panel[] Panels() { lock(panels) return panels.ToArray(); }

    internal sealed class Panel(TerminalControls owner, Func<Block,IReadOnlyList<TerminalWidget>> build,
        object sync) : IDisposable
    {
        internal string? Tab { get; init; }
        internal Guid Id { get; }=Guid.NewGuid();
        private bool disposed;

        internal TerminalField[] Read(Block block)
        {
            lock(sync)
            {
                if(disposed || block.Context.WorldStopping.IsCancellationRequested || !block.Exists) return [];
                return build(block).Select(w=>w.Write==null ? w.Field with { Enabled=false } : w.Field).ToArray();
            }
        }

        internal void Apply(Block block,TerminalField original,TerminalEdit edit,CancellationToken token)
        {
            lock(sync)
            {
                token.ThrowIfCancellationRequested();
                if(disposed || block.Context.WorldStopping.IsCancellationRequested || !block.Exists)
                    throw new InvalidOperationException("Block or panel unloaded.");
                var widget=build(block).SingleOrDefault(w=>w.Field.Id==original.Id);
                if(widget?.Write==null || !original.Enabled || !widget.Field.Enabled)
                    throw new InvalidOperationException("Control unavailable.");
                var f=widget.Field;
                if(f.Kind!=original.Kind || f.Min!=original.Min || f.Max!=original.Max ||
                    f.SliderMin!=original.SliderMin || f.SliderMax!=original.SliderMax || f.Logarithmic!=original.Logarithmic ||
                    f.Multiple!=original.Multiple || !f.Choices.SequenceEqual(original.Choices))
                    throw new InvalidOperationException("Control changed. Reopen the terminal.");
                if(edit.Value<f.Min || edit.Value>f.Max) throw new ArgumentOutOfRangeException(nameof(edit));
                if(f.Kind==TerminalKind.List && (edit.Selected.IsDefault || (!f.Multiple && edit.Selected.Length>1) ||
                    edit.Selected.Any(i=>i<0 || i>=f.Choices.Length) || edit.Selected.Distinct().Count()!=edit.Selected.Length))
                    throw new ArgumentException("Invalid selection.");
                if(f.Kind==TerminalKind.Choice && (uint)edit.Value>=(uint)f.Choices.Length)
                    throw new ArgumentException("Invalid choice.");
                token.ThrowIfCancellationRequested();
                widget.Write(edit);
            }
        }

        public void Dispose()
        {
            lock(sync) disposed=true;
            lock(owner.panels) owner.panels.Remove(this);
        }
    }
}
