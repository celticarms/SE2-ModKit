namespace SE2ML;

/// <summary>A local sound request. Stop or Dispose releases this instance only.
/// Playback runs on the client scene thread. A newly queued sound may still be starting.</summary>
public sealed class SoundPlayback : IDisposable
{
    private readonly object gate=new();
    private readonly CancellationToken lifetime;
    private readonly Action<string> log;
    private ISoundVoice? voice;
    private WorldPoint? location;
    private float gain;
    private float applied=-1;
    private bool stopped;
    private bool fade;
    internal SoundPlayback(string path,WorldPoint? position,float volume,ModContext owner)
    {
        EventPath=path;
        lifetime=owner.JobStopping;
        log=owner.Log;
        location=position;
        Volume=volume;
    }

    internal Func<ISoundVoice?>? Imported { get; init; }
    public string EventPath { get; }
    public bool IsPlaying { get { lock(gate) return !stopped && !lifetime.IsCancellationRequested; } }
    /// <summary>True for looping events, null until a native voice has started.</summary>
    public bool? Looping { get { lock(gate) return looping; } }
    private bool? looping;
    public float Volume
    {
        get { lock(gate) return gain; }
        set
        {
            if(!float.IsFinite(value) || value<0 || value>1) throw new ArgumentOutOfRangeException(nameof(value));
            lock(gate) gain=value;
        }
    }
    public WorldPoint? Position { get { lock(gate) return location; } }
    public void MoveTo(WorldPoint position)
    {
        Validate(position);
        lock(gate)
        {
            if(location==null) throw new InvalidOperationException("A listener-relative effect has no world position.");
            location=position;
        }
    }
    internal static void Validate(WorldPoint p)
    {
        if(!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
            throw new ArgumentOutOfRangeException(nameof(p));
    }

    public void Stop(bool fadeOut=false)
    {
        lock(gate) { fade=fadeOut && !stopped; stopped=true; }
    }
    public void Dispose()=>Stop();

    // Only the client scene calls Tick. No game object escapes to a mod callback.
    internal bool Tick(Func<string,bool,ISoundVoice?> create)
    {
        lock(gate)
        {
            try
            {
                if(!stopped && !lifetime.IsCancellationRequested)
                {
                    bool start=voice==null;
                    if(start)
                    {
                        voice=Imported==null ? create(EventPath,location!=null) : Imported();
                        if(voice==null) throw new InvalidOperationException("The audio manager declined this effect.");
                        looping=voice.Looping;
                    }
                    if(start || voice!.Playing)
                    {
                        if(location is { } point) voice!.Move(point);
                        if(applied!=gain) { voice!.Volume(gain); applied=gain; }
                        if(start) voice!.Play();
                        return true;
                    }
                }
            }
            catch(Exception e) { log($"Sound {EventPath} failed: {e.Message}"); }
            stopped=true;
            try { voice?.Release(fade && !lifetime.IsCancellationRequested); }
            catch(Exception e) { log($"Sound {EventPath} release failed: {e.Message}"); }
            voice=null;
            return false;
        }
    }
}

internal interface ISoundVoice
{
    bool Playing { get; }
    bool Looping { get; }
    void Move(WorldPoint point);
    void Volume(float gain);
    void Play();
    void Release(bool fadeOut);
}

// Per-client catalog. Only the scene thread creates, updates or releases native voices.
internal sealed class SoundStage(IEnumerable<string> paths,Func<string,bool,ISoundVoice?> create) : IDisposable
{
    internal Func<WaveEffect,bool,ISoundVoice?>? OpenWave { get; init; }
    internal static SoundStage? Current;
    private readonly HashSet<string> events=paths.Where(SupportedPath).ToHashSet(StringComparer.Ordinal);
    private readonly List<SoundPlayback> active=[];
    private bool closed;
    internal static bool SupportedPath(string path) =>
        path.Length<=256 && !path.Any(char.IsControl) &&
        (path.StartsWith("event:/SFX/",StringComparison.Ordinal) ||
         path.StartsWith("event:/UI/Block/",StringComparison.Ordinal) ||
         path is "event:/UI/HudClick" or "event:/UI/HudMouseOver" or "event:/UI/HudUnable" or
             "event:/UI/HudUse" or "event:/UI/SoundBlock/Warning");

    internal SoundPlayback? Add(string path,WorldPoint? point,float volume,ModContext owner,WaveEffect? clip=null,bool loop=false)
    {
        lock(active)
        {
            if(closed || active.Count>=64 || (clip==null ? !events.Contains(path) : OpenWave==null) || owner.JobStopping.IsCancellationRequested) return null;
            var sound=new SoundPlayback(path,point,volume,owner){Imported=clip==null ? null : ()=>OpenWave!(clip,loop)};
            active.Add(sound);
            return sound;
        }
    }

    internal bool Busy { get { lock(active) return active.Count!=0; } }
    internal void Tick()
    {
        lock(active)
            for(int i=active.Count-1;i>=0;i--)
                if(!active[i].Tick(create)) active.RemoveAt(i);
    }
    public void Dispose()
    {
        Interlocked.CompareExchange(ref Current,null,this);
        lock(active)
        {
            closed=true;
            foreach(var sound in active) { sound.Stop(); sound.Tick(create); }
            active.Clear();
        }
    }
}

public sealed partial class ModContext
{
    /// <summary>Request a local sound effect from SE2's current catalog. Omit position for a
    /// listener-relative sound. Null means unavailable, unknown, stopped or at the client voice limit.</summary>
    public SoundPlayback? PlaySound(string eventPath,WorldPoint? position=null,float volume=1f)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventPath);
        if(position is { } point) SoundPlayback.Validate(point);
        if(!float.IsFinite(volume) || volume<0 || volume>1) throw new ArgumentOutOfRangeException(nameof(volume));
        return Volatile.Read(ref SoundStage.Current)?.Add(eventPath,position,volume,this);
    }
}
