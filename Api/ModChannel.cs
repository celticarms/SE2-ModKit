using System.Text.Json;

namespace SE2ML;

// The adapter supplies authenticated sender metadata separately from the untrusted payload.
// Dispatch in order on one thread. A null destination on the server means broadcast.
public interface IModTransport
{
    IDisposable Listen(string mod,ushort channel,Action<PeerMessage> receive);
    bool Send(string mod,ushort channel,int? destination,byte[] data);
}

public sealed record PeerMessage(int? ClientId,bool FromServer,byte[] Data);

public sealed partial class ModContext
{
    public ModChannel OpenChannel(ushort channel,Action<PeerMessage> receive,IModTransport? transport=null) =>
        new(Id,channel,()=>Session,JobStopping,receive,transport);

    public SharedSetting<T> ShareSetting<T>(ushort channel,string key,T fallback,IModTransport? transport=null) =>
        new(Id,channel,()=>Session,JobStopping,()=>Settings,key,fallback,transport);
}

public sealed class ModChannel : IDisposable
{
    public const int MaxBytes=16384;
    private readonly string mod;
    private readonly ushort channel;
    private readonly Func<SessionInfo?> session;
    private readonly Action<PeerMessage> receive;
    private readonly IModTransport? transport;
    private readonly CancellationTokenRegistration cleanup;
    private IDisposable? subscription;
    private int closed;

    internal ModChannel(string mod,ushort channel,Func<SessionInfo?> session,CancellationToken token,
        Action<PeerMessage> receive,IModTransport? transport)
    {
        token.ThrowIfCancellationRequested();
        this.mod=mod;
        this.channel=channel;
        this.session=session;
        this.receive=receive??throw new ArgumentNullException(nameof(receive));
        this.transport=transport;
        subscription=transport?.Listen(mod,channel,Receive);
        cleanup=token.Register(Close);
    }

    private void Receive(PeerMessage message)
    {
        if(Volatile.Read(ref closed)!=0 || message.Data is not { Length:<=MaxBytes } || session() is not {} state) return;
        if(message.FromServer)
        {
            if(message.ClientId!=null || state.Role is not (NetworkRole.RemoteClient or NetworkRole.SinglePlayer)) return;
        }
        else if(!state.HasServerAuthority || message.ClientId is not int id || !state.ConnectedClients.Contains(id)) return;
        receive(message with { Data=message.Data.ToArray() });
    }

    public bool ToServer(byte[] data) => Send(data,null,false);
    public bool Broadcast(byte[] data) => Send(data,null,true);
    public bool ToClient(int clientId,byte[] data) => Send(data,clientId,true);

    private bool Send(byte[] data,int? destination,bool server)
    {
        ArgumentNullException.ThrowIfNull(data);
        if(Volatile.Read(ref closed)!=0 || data.Length>MaxBytes || session() is not {} state) return false;
        if(server && (!state.HasServerAuthority || destination is int id && !state.ConnectedClients.Contains(id))) return false;
        if(state.Role==NetworkRole.SinglePlayer && state.HasServerAuthority && destination==null)
        {
            Receive(new(null,true,data));
            return true;
        }
        if(!server && state.Role!=NetworkRole.RemoteClient) return false;
        return transport?.Send(mod,channel,destination,data.ToArray())==true;
    }

    private void Close()
    {
        Interlocked.Exchange(ref closed,1);
        Interlocked.Exchange(ref subscription,null)?.Dispose();
    }

    public void Dispose() { Close(); cleanup.Unregister(); }
}

/// <summary>One server-owned, JSON-serializable value on a dedicated mod channel.</summary>
public sealed class SharedSetting<T> : IDisposable
{
    private sealed record Snapshot(string Key,long Revision,T Value);
    private readonly ModChannel channel;
    private readonly string name;
    private readonly Func<SessionInfo?> session;
    private readonly CancellationToken token;
    private readonly Func<ModSettings> store;
    private Snapshot current;
    private bool disposed;
    public long Revision => current.Revision;
    public T Value => current.Value;
    public event Action<T>? Changed;

    internal SharedSetting(string mod,ushort number,Func<SessionInfo?> session,CancellationToken token,
        Func<ModSettings> store,string key,T fallback,IModTransport? transport)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        token.ThrowIfCancellationRequested();
        this.session=session;
        this.token=token;
        this.store=store;
        name="shared/"+key;
        var state=session()??throw new InvalidOperationException("Wait for a session.");
        current=new(key,0,fallback);
        if(state.HasServerAuthority)
        {
            current=store().Read(name,new Snapshot(key,1,fallback));
            if(current.Key!=key || current.Revision<1) throw new InvalidDataException("Invalid saved setting.");
            Encode(current);
        }
        else if(state.Role!=NetworkRole.RemoteClient) throw new InvalidOperationException("Wait for a network role.");
        channel=new(mod,number,session,token,Receive,transport);
        if(!state.HasServerAuthority) Request();
    }

    private static byte[] Encode(Snapshot value)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        if(bytes.Length>ModChannel.MaxBytes) throw new ArgumentException("Setting exceeds the channel size limit.");
        return bytes;
    }

    public bool Request() => session()?.Role==NetworkRole.RemoteClient && channel.ToServer([]);
    public bool Publish() => session()?.HasServerAuthority==true && channel.Broadcast(Encode(current));

    public bool TrySet(T value)
    {
        if(disposed || token.IsCancellationRequested || session()?.HasServerAuthority!=true) return false;
        var next=new Snapshot(current.Key,checked(Revision+1),value);
        var data=Encode(next);
        store().Write(name,next);
        current=next;
        channel.Broadcast(data);
        Changed?.Invoke(value);
        return true;
    }

    private void Receive(PeerMessage message)
    {
        if(disposed || token.IsCancellationRequested) return;
        if(session()?.HasServerAuthority==true)
        {
            if(message is { ClientId:int id,Data.Length:0 }) channel.ToClient(id,Encode(current));
            return;
        }
        if(!message.FromServer || session()?.Role!=NetworkRole.RemoteClient) return;
        Snapshot? update;
        try { update=JsonSerializer.Deserialize<Snapshot>(message.Data); }
        catch(JsonException) { return; }
        if(update==null || update.Key!=current.Key || update.Revision<=Revision) return;
        current=update;
        Changed?.Invoke(Value);
    }

    public void Dispose()
    {
        disposed=true;
        channel.Dispose();
        Changed=null;
    }
}
