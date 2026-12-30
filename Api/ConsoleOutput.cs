namespace SE2ML;

public enum ConsoleSeverity { Debug,Info,Warning,Error,Critical }

public sealed partial class ModContext
{
    /// <summary>Write one attributed log entry and mirror it to the optional developer console.</summary>
    public void WriteToConsole(string message,ConsoleSeverity severity=ConsoleSeverity.Info)
    {
        if(Stopping.IsCancellationRequested) return;
        string line=severity==ConsoleSeverity.Info ? message : $"[{severity}] {message}";
        Log(line);
        ConsoleOutput.Enqueue($"[{id}] {line}",severity);
    }
}

internal static class ConsoleOutput
{
    internal readonly record struct Line(string Text,ConsoleSeverity Severity);
    private static readonly Queue<Line> pending=new();

    internal static void Enqueue(string text,ConsoleSeverity severity)
    {
        lock(pending)
        {
            if(pending.Count==256) pending.Dequeue();
            pending.Enqueue(new(text.Length>4096 ? text[..4095]+"…" : text,severity));
        }
    }

    internal static Line[] Drain(int max)
    {
        lock(pending)
        {
            if(pending.Count==0 || max<=0) return [];
            var batch=new Line[Math.Min(max,pending.Count)];
            for(int i=0;i<batch.Length;i++) batch[i]=pending.Dequeue();
            return batch;
        }
    }
}
