using System.Diagnostics;

namespace SE2ML;

internal sealed class Lifecycle(Action<WorldInfo,bool> notify)
{
    private long sequence;
    private bool loading;
    public WorldInfo? Current { get; private set; }

    public void Accept(string line)
    {
        if (!line.Contains(" ->  ",StringComparison.Ordinal)) return;
        var message = line[(line.IndexOf(" ->  ",StringComparison.Ordinal)+5)..];
        if (message == "LOADING_BEGIN|Session")
        {
            End();
            loading = true;
        }
        else if (loading && message.StartsWith("LOADING_TIME|Session|",StringComparison.Ordinal))
        {
            loading = false;
            Current = new(++sequence);
            notify(Current,true);
        }
        else if (message.StartsWith("GameAppComponent.TransitionToMainMenu()",StringComparison.Ordinal)
            || message == "GameAppComponent.Disconnect() - END"
            || message == "LOADING_BEGIN|ApplicationExit"
            || message == "GameCoreScene UnloadAllScenes GameClient" && Current != null)
            End();
    }

    public void End()
    {
        loading = false;
        var previous = Current;
        Current = null;
        if (previous != null) notify(previous,false);
    }
}

internal static class Bridge
{
    private static Dictionary<long,BlockInfo> blocks = [];
    private static long nextId;
    internal static BlockInfo[] Snapshot() { lock (IndexLock) return blocks.Values.ToArray(); }
    internal static BlockInfo? Find(long id) { lock (IndexLock) return blocks.GetValueOrDefault(id); }

    internal static void Install(Action<string> log, Action<WorldInfo,bool> publish)
    {
        var lifecycle = new Lifecycle((world,loaded) => {
            Reset(loaded ? world.Id : 0);
            publish(world,loaded);
        });
        var gate = new object();
        var stopping = false;
        AppDomain.CurrentDomain.ProcessExit += (_,_) => {
            lock (gate) { stopping = true; lifecycle.End(); }
        };
        _ = Task.Run(async () => {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SpaceEngineers2","Temp","Logs");
                var started = Process.GetCurrentProcess().StartTime.ToUniversalTime().AddSeconds(-2);
                string? path = null;
                while (path == null)
                {
                    await Task.Delay(250);
                    if (Directory.Exists(folder))
                        path = Directory.EnumerateFiles(folder,$"SpaceEngineers2_*_{Environment.ProcessId}.log")
                            .FirstOrDefault(p => File.GetLastWriteTimeUtc(p) >= started);
                }
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                log("Watching session transitions");
                var pending = "";
                var buffer = new char[16384];
                while (true)
                {
                    int size = reader.Read(buffer);
                    if (size == 0) { await Task.Delay(200); continue; }
                    var lines = (pending + new string(buffer,0,size)).Split('\n');
                    pending = lines[^1];
                    for (int i=0;i<lines.Length-1;i++)
                        lock (gate)
                        {
                            if (stopping) return;
                            lifecycle.Accept(lines[i].TrimEnd('\r'));
                        }
                }
            }
            catch (Exception ex) { log($"Session monitor failed: {ex}"); }
        });
    }

    internal static void Reset(long id)
    {
        lock (IndexLock) { active = id; Volatile.Write(ref blocks, []); }
    }

    private static long nativeSequence;
    private static bool nativeMode;
    internal static WorldInfo? SetSession(BlockInfo[]? snapshot, Action<int,long>? bind = null)
    {
        lock (IndexLock)
        {
            nativeMode = true;
            if (snapshot == null)
            {
                if (active == 0) return null;
                var previous = new WorldInfo(active);
                Reset(0);
                return previous;
            }
            if (active != 0) return null;
            var index = new Dictionary<long,BlockInfo>(snapshot.Length);
            int position = 0;
            foreach (var block in snapshot)
            {
                var id = Interlocked.Increment(ref nextId);
                index.Add(id,block with { Id = id });
                bind?.Invoke(position++,id);
            }
            Volatile.Write(ref blocks,index);
            return new WorldInfo(active = ++nativeSequence);
        }
    }

    internal static BlockInfo? AddBlock(BlockInfo template)
    {
        lock (IndexLock)
        {
            if (!nativeMode || active == 0) return null;
            var block = template with { Id = ++nextId };
            blocks.Add(block.Id,block);
            return block;
        }
    }

    internal static BlockInfo? RemoveBlock(long id)
    {
        lock (IndexLock)
            return nativeMode && active != 0 && blocks.Remove(id,out var block) ? block : null;
    }

    private static readonly SemaphoreSlim ReaderGate = new(1);
    internal static async Task<BlockInfo[]> CaptureAsync(long worldId, Action<string> log)
    {
        await ReaderGate.WaitAsync();
        try
        {
            lock (IndexLock)
            {
                if (worldId <= 0 || active != worldId) return [];
                if (nativeMode) return Snapshot();
            }
            return await ReadAsync(worldId,log);
        }
        finally { ReaderGate.Release(); }
    }

    private static async Task<BlockInfo[]> ReadAsync(long worldId, Action<string> log)
    {
        var start = new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(typeof(Bridge).Assembly.Location)!,
            "Reader","BlockReader.exe")) { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true };
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw new TimeoutException("Block snapshot timed out");
        }
        var output = await stdout;
        log((await errors).Trim());
        if (process.ExitCode != 0) throw new InvalidOperationException("Block reader failed");
        var result = new Dictionary<long,BlockInfo>();
        foreach (var line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('|');
            var id = Interlocked.Increment(ref nextId);
            result.Add(id,new(id,long.Parse(parts[0]),Guid.Parse(parts[1]),parts[2]));
        }
        lock (IndexLock)
        {
            if (active != worldId) return [];
            Volatile.Write(ref blocks,result);
            return result.Values.ToArray();
        }
    }
    private static readonly object IndexLock = new();
    private static long active;
}
