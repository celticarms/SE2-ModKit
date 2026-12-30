using Keen.VRage.Core.Services.Data;
using Keen.VRage.Multiplayer;
using Keen.VRage.Multiplayer.Transport.OutOfProcess.Server;
using Keen.VRage.Multiplayer.Transport.OutOfProcess.Client;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver : IConnectedClientsListener
{
    private readonly PeerRoster peers=new();
    internal static PeerRoster? ActivePeers;
    public void OnClientConnected(ClientId client,GameServiceUser user)
    {
        if(!closed && client!=ClientId.Server) peers.Set(client.Id,true);
    }
    public void OnClientDisconnected(ClientId client)=>peers.Set(client.Id,false);
    private NetworkRole ServerRole()
    {
        if(!Keen.Game2.Simulation.GameFeatureConfig.MultiplayerEnabled) return NetworkRole.SinglePlayer;
        if(Session.SessionComponents.TryGet<OutOfProcessServerPeerTransportSessionComponent>()!=null)
            return NetworkRole.Host;
        return NetworkRole.Unknown;
    }
}

public sealed partial class ClientObserver
{
    private bool remote;
    private void OpenRemoteSession()
    {
        if(ClientAccess.Current!=null || !Keen.Game2.Simulation.GameFeatureConfig.MultiplayerEnabled ||
            Session.SessionComponents.TryGet<OutOfProcessClientPeerTransportSessionComponent>()==null) return;
        remote=true;
        ClientAccess.Open(new SessionInfo("Remote session",false,false,null,null,null,null,null)
            { Role=NetworkRole.RemoteClient,LocalPlatformId=ReadPlatformId(Session) },[]);
        LoaderRuntime.PublishSession([]);
    }
}
