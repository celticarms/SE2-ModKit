using System.Collections.Immutable;

namespace SE2ML;

public enum NetworkRole { Unknown, SinglePlayer, Host, DedicatedServer, RemoteClient }
public readonly record struct PeerChange(int ClientId,bool Connected);
public sealed partial record SessionInfo
{
    public NetworkRole Role { get; init; }
    public ImmutableArray<int> ConnectedClients { get; init; }=[];
    public bool HasServerAuthority => IsServer && Role is NetworkRole.SinglePlayer or NetworkRole.Host or NetworkRole.DedicatedServer;
}

internal sealed class PeerRoster
{
    private readonly object gate=new();
    private ImmutableArray<int> current=[];
    internal ImmutableArray<int> Snapshot { get { lock(gate) return current; } }
    internal void Set(int id,bool present)
    {
        lock(gate)
        {
            if(current.Contains(id)==present) return;
            current=present?current.Add(id).Sort():current.Remove(id);
        }
    }
}

public sealed partial class ModContext
{
    /// <summary>Report connections visible at client frame boundaries, including the initial roster.</summary>
    public IDisposable OnPeerChanged(Action<PeerChange> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ImmutableArray<int> previous=[];
        return OnClientFrame(frame=>
        {
            var current=frame.Session.ConnectedClients;
            if(previous==current) return;
            foreach(int id in previous) if(!current.Contains(id)) changed(new(id,false));
            foreach(int id in current) if(!previous.Contains(id)) changed(new(id,true));
            previous=current;
        });
    }
}
