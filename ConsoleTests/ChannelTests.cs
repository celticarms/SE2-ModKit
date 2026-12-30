using SE2ML;

internal static class ChannelTests
{
    private sealed class Link(bool server) : IModTransport
    {
        internal Link? Other;
        internal readonly Dictionary<(string,ushort),Action<PeerMessage>> Listeners=[];
        internal byte[]? Last;
        private sealed class Cleanup(Action action) : IDisposable { public void Dispose()=>action(); }
        public IDisposable Listen(string mod,ushort channel,Action<PeerMessage> receive)
        {
            Listeners.Add((mod,channel),receive);
            return new Cleanup(()=>Listeners.Remove((mod,channel)));
        }
        public bool Send(string mod,ushort channel,int? destination,byte[] data)
        {
            if(destination is not (null or 7) || !Other!.Listeners.TryGetValue((mod,channel),out var handler)) return false;
            Last=data;
            handler(new(server?null:7,server,data));
            return true;
        }
    }

    internal static void Run()
    {
        static void Check(bool ok) { if(!ok) throw new Exception("Channel test failed"); }
        var host=new SessionInfo("test",true,false,true,null,null,42,null){ Role=NetworkRole.Host,ConnectedClients=[7] };
        var remote=host with { Role=NetworkRole.RemoteClient,IsServer=false,ConnectedClients=[] };
        var a=new Link(true);
        var b=new Link(false){Other=a};
        a.Other=b;
        using var life=new CancellationTokenSource();
        int received=0;
        using var server=new ModChannel("test",1,()=>host,life.Token,p=>received+=p.Data[0],a);
        using var client=new ModChannel("test",1,()=>remote,life.Token,p=>received+=p.Data[0],b);
        Check(client.ToServer([2]) && server.ToClient(7,[3]) && received==5);
        Check(!client.Broadcast([1]) && !server.ToClient(8,[1]) && !client.ToServer(new byte[16385]));
        a.Listeners[("test",1)](new(8,false,[9]));
        b.Listeners[("test",1)](new(7,true,[9]));
        Check(received==5);
        var root=Directory.CreateTempSubdirectory();
        try
        {
            ModSettings Store()=>new(root.FullName,"test","world",null,life.Token,null);
            using var setting=new SharedSetting<int>("test",2,()=>host,life.Token,Store,"limit",4,a);
            using var replica=new SharedSetting<int>("test",2,()=>remote,life.Token,()=>throw new Exception(),"limit",0,b);
            var old=a.Last!;
            Check(replica.Value==4 && !replica.TrySet(99));
            int notifications=0;
            replica.Changed+=_=>notifications++;
            Check(setting.TrySet(12) && replica.Value==12);
            b.Listeners[("test",2)](new(null,true,old));
            b.Listeners[("test",2)](new(null,true,[42]));
            Check(replica.Value==12 && notifications==1);
            setting.Dispose();
            using var reopened=new SharedSetting<int>("test",2,()=>host,life.Token,Store,"limit",0,a);
            Check(reopened.Value==12 && reopened.Revision==2);
            life.Cancel();
            Check(!reopened.TrySet(44) && !server.Broadcast([1]) && a.Listeners.Count+b.Listeners.Count==0);
        }
        finally { root.Delete(true); }
        Console.WriteLine("Peer routing, spoof rejection, settings sync, persistence and cancellation passed.");
    }
}
