using Keen.VRage.Audio;
using System.Collections.Immutable;

namespace SE2ML.Native;

// Borrowed game voices stay owned by Keen. Only retain voices while attenuating them.
internal sealed class EffectMixer : IDisposable
{
    private readonly Dictionary<IAudioEventInstance, RelativeVolume> adjusted = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IAudioEventInstance> seen = new(ReferenceEqualityComparer.Instance);
    private readonly List<SoundSource> sources = [];
    private readonly object gate = new();

    public void Observe(IAudioEventInstance voice, BlockInfo? block)
    {
        lock (gate)
        {
            if (!seen.Add(voice) || voice.IsInvalid || !voice.IsPlaying) return;
            var path = voice.Path.Path;
            if (!SoundRequests.Allowed(path)) return;
            var name = block == null ? null : ClientAccess.Definitions.GetValueOrDefault(block.DefinitionId)?.Subtype ?? block.ComponentType;
            var group = SoundRequests.Classify(path, name);
            var factor = SoundRequests.Gain(path, group, block?.Id, block?.DefinitionId);
            float current = voice.GetVolume();
            if (!float.IsFinite(current) || current < 0) return;
            if (!adjusted.TryGetValue(voice, out var state) || state.Path != path)
            {
                Forget(voice);
                state = new(path);
                if (factor != 1)
                {
                    voice.OnClear += Forget;
                    adjusted.Add(voice, state);
                }
            }
            float target = state.Apply(current, factor);
            if (target != current)
            {
                voice.SetVolume(target);
                target = voice.GetVolume();
                state.Confirm(target);
            }
            if (factor == 1) Forget(voice);
            sources.Add(new(path, group, block?.Id, block?.DefinitionId, state.Original, target));
        }
    }

    private void Forget(IAudioEventInstance voice)
    {
        lock (gate) if (adjusted.Remove(voice)) voice.OnClear -= Forget;
    }

    public void Finish(bool all = false)
    {
        lock (gate)
        {
            foreach (var (voice, state) in adjusted.ToArray())
            {
                try
                {
                    if (!all && seen.Contains(voice) && !voice.IsInvalid && voice.IsPlaying) continue;
                    if (!voice.IsInvalid && voice.Path.Path == state.Path && state.Owns(voice.GetVolume()))
                        voice.SetVolume(state.Original);
                }
                catch (Exception ex) { LoaderRuntime.Log($"Sound restoration skipped: {ex.Message}"); }
                Forget(voice);
            }
            SoundRequests.Snapshot = new(SoundRequests.Snapshot.Paths, sources.ToImmutableArray());
            sources.Clear();
            seen.Clear();
        }
    }
    public void Dispose() => Finish(true);
}
