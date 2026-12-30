using FMOD;
using FMOD.Studio;

namespace SE2ML.Native;

// Owned by one client session. Keep the original instance gain across ticks,
// including changes to the requested multiplier while an effect is playing.
internal sealed class EffectMixer : IDisposable
{
    private readonly record struct State(EventInstance Instance, nint Description, float Before, float Applied);
    private readonly Dictionary<nint, State> touched = new();
    private readonly HashSet<nint> seen = new();
    private readonly List<nint> expired = new();
    private readonly List<(EventDescription Effect, float Gain)> targets = new();
    internal int Active => touched.Count;
    internal int Resolved => targets.Count;

    internal void Configure(IReadOnlyDictionary<string,float> gains, Func<string,EventDescription?> resolve)
    {
        targets.Clear();
        foreach (var (path,gain) in gains)
            if (resolve(path) is { } effect && effect.isValid())
                targets.Add((effect,gain));
    }

    internal void Tick()
    {
        seen.Clear();
        foreach (var (effect,gain) in targets)
        {
            if (effect.getInstanceCount(out int count) != RESULT.OK || count == 0 ||
                effect.getInstanceList(out var instances) != RESULT.OK) continue;
            foreach (var instance in instances)
            {
                if (instance.getVolume(out float current) != RESULT.OK || !float.IsFinite(current)) continue;
                var id = instance.handle;
                bool owned = touched.TryGetValue(id,out var old) && old.Description == effect.handle &&
                    Math.Abs(current-old.Applied) < 0.000001f;
                float before = owned ? old.Before : current;
                float desired = before * gain;
                if (desired != current && instance.setVolume(desired) != RESULT.OK) continue;
                seen.Add(id);
                touched[id] = new(instance,effect.handle,before,desired);
            }
        }
        expired.Clear();
        foreach (var (id,record) in touched)
        {
            if (seen.Contains(id)) continue;
            Restore(record);
            expired.Add(id);
        }
        foreach (var id in expired) touched.Remove(id);
    }

    private static void Restore(State record)
    {
        // Released handles can go stale. Never undo a later write by the engine.
        var instance = record.Instance;
        if (instance.isValid() && instance.getDescription(out var description) == RESULT.OK &&
            description.handle == record.Description && instance.getVolume(out var current) == RESULT.OK &&
            Math.Abs(current-record.Applied) < 0.000001f)
            instance.setVolume(record.Before);
    }

    public void Dispose()
    {
        foreach (var record in touched.Values) Restore(record);
        touched.Clear();
        targets.Clear();
    }
}
