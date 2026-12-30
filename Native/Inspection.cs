using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

public sealed class CameraObserver : SessionComponent
{
    internal static CameraObserver? Current;
    protected override void OnSessionLoaded() => Volatile.Write(ref Current,this);
    protected override void OnBeforeSessionUnloaded() => Interlocked.CompareExchange(ref Current,null,this);

    internal async Task<(Vector3D origin, Vector3D direction)> Aim()
    {
        var scene = Session.Scene;
        await scene.MoveToDCS();
        if (Current != this || !scene.IsCurrentThreadDCS()) throw new InvalidOperationException("Camera session ended.");
        foreach (var entity in Session.Entities)
        foreach (var part in entity.Components)
        {
            if (part is not CameraComponent cam || cam.Resolution.X <= 0 || cam.Resolution.Y <= 0) continue;
            var center = new Vector2(cam.Resolution.X * .5f,cam.Resolution.Y * .5f);
            var start = cam.ScreenToWorldPoint(center,1f);
            var end = cam.ScreenToWorldPoint(center,.01f);
            var direction = Vector3D.Normalize(end-start);
            return (start,direction);
        }
        throw new InvalidOperationException("No active camera. Use inspect <id>.");
    }
}

public sealed partial class BlockObserver
{
    private async Task<BlockInspection?> InspectBlock(long? id)
    {
        if (closed) throw new InvalidOperationException("Session closed");
        var scene = Session.Scene;
        (Vector3D origin,Vector3D direction) aim = default;
        if (id == null)
        {
            var client = Volatile.Read(ref CameraObserver.Current) ?? throw new InvalidOperationException("Client camera unavailable.");
            aim = await client.Aim().ConfigureAwait(false);
        }
        await scene.MoveToDCS();
        if (closed || !scene.IsCurrentThreadDCS() || Session.IsUnloading) return null;
        CubeBlockComponent? match = null;
        if (id.HasValue)
        {
            foreach (var pair in ids) if (pair.Value == id.Value) { match = pair.Key; break; }
        }
        else
        {
            float nearest = 100f;
            foreach (var group in ids.Keys.GroupBy(b => b.Grid))
            {
                var transform = group.Key.GetWorldTransform(Vector3I.Zero);
                var inverse = Quaternion.Conjugate(transform.Orientation);
                var local = new Ray(inverse * (Vector3)(aim.origin-transform.Position),inverse * (Vector3)aim.direction);
                var hit = CubeGridComponent.TryGetClosestIntersectedBlock(group.ToArray(),local,out _,out var distance);
                if (hit != null && distance >= 0 && distance < nearest) { nearest = distance; match = hit; }
            }
        }
        if (match == null) return null;
        var key = ids[match];
        return new(Read(match) with { Id = key },match.Grid.DisplayName.ToString(), powered.ContainsKey(key));
    }
}
