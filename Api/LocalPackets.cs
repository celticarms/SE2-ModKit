namespace SE2ML;

public sealed partial record SessionInfo
{
    /// <summary>True when the native local host has multiplayer disabled. False also covers unknown modes.</summary>
    public bool LocalOnly { get; init; }
}

/// <summary>One local delivery. SenderId is zero when the platform identity isn't available.</summary>
public sealed record LocalPacket(ushort Channel,byte[] Data,ulong SenderId,bool FromServer);

public sealed partial class ModContext
{
    /// <summary>Listen on a binary channel isolated from object messages. Each listener gets its own bytes.</summary>
    public IDisposable ListenForLocalPacket(ushort channel,Action<LocalPacket> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Listen(new(channel,true),value =>
        {
            var packet=(LocalPacket)value;
            handler(packet with { Data=(byte[])packet.Data.Clone() });
        });
    }

    /// <summary>Synchronously deliver to the in-process host. A supplied ID must match the local account.
    /// Returns the number of handlers that completed. This never transmits over the network.</summary>
    public int SendLocalPacket(ushort channel,byte[] payload,ulong? recipient=null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if(JobStopping.IsCancellationRequested ||
            Session is not { IsServer:true, IsDedicated:false, LocalOnly:true } host) return 0;
        if(recipient.HasValue && (recipient==0 || recipient!=host.LocalPlatformId)) return 0;
        return Send(new(channel,true),new LocalPacket(channel,(byte[])payload.Clone(),host.LocalPlatformId,true));
    }
}
