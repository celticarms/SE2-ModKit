using System.Reflection;

namespace SE2ML;

public sealed partial class ModContext
{
    private static readonly Lazy<string[][]> members=new(()=>
        new[]{typeof(ModContext),typeof(Block),typeof(TerminalControls),typeof(HudWindow),typeof(GridAssembly),
            typeof(InventoryAccess),typeof(StationAccess),typeof(RecipeCatalog),typeof(SessionInfo)}
        .SelectMany(type=>type.GetMembers(BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.DeclaredOnly)
            .Where(m=>m is MethodInfo { IsSpecialName:false } or PropertyInfo or EventInfo)
            .Select(m=>new[]{type.Name,m.Name,m is MethodInfo method ?
                string.Join(", ",method.GetParameters().Select(p=>p.Name)):m.MemberType.ToString()}))
        .OrderBy(row=>row[0]).ThenBy(row=>row[1]).ToArray());

    /// <summary>Build a searchable read-only explorer. Open the returned window from a command or button.</summary>
    public HudWindow CreateExplorer(string id="explorer")
    {
        var methods=members.Value;
        string[][] devices=[],grids=[],flows=[];
        var window=new HudWindow(this,id,"SE2API Explorer",1050)
            .Tab("API").Table(["Type","Member","Parameters"],()=>methods)
            .Tab("Devices").Table(["ID","Grid","Device","Enabled"],()=>Volatile.Read(ref devices))
            .Tab("Grids").Table(["ID","Name","Blocks","Mechanical"],()=>Volatile.Read(ref grids))
            .Tab("Resources").Table(["Grid","Resource","Need","Delivered"],()=>Volatile.Read(ref flows));
        window.AttachRefresh(Every(TimeSpan.FromSeconds(1),token=>
        {
            if(!window.IsOpen) return Task.CompletedTask;
            var blocks=GetBlocks();
            var units=new List<string[]>();
            var rates=new List<(long Grid,ResourceInput Rate)>();
            foreach(var block in blocks)
            {
                token.ThrowIfCancellationRequested();
                if(GetDevice(block.Id) is {} device)
                    units.Add([block.Id.ToString(),block.GridId.ToString(),device.Name,device.Enabled?.ToString()??"-"]);
                foreach(var input in GetResourceInputs(block.Id)) rates.Add((block.GridId,input));
            }
            Volatile.Write(ref devices,units.ToArray());
            Volatile.Write(ref grids,blocks.GroupBy(b=>b.GridId).OrderBy(g=>g.Key).Select(g=>new[]{
                g.Key.ToString(),g.First().GridName??"",g.Count().ToString(),string.Join(",",GetGridGroup(g.Key,GridLinkKind.Mechanical))}).ToArray());
            Volatile.Write(ref flows,rates.GroupBy(r=>(r.Grid,r.Rate.Resource)).OrderBy(g=>g.Key.Grid).Select(g=>new[]{
                g.Key.Grid.ToString(),g.Key.Resource,g.Sum(r=>r.Rate.Required).ToString("0.###"),g.Sum(r=>r.Rate.Current).ToString("0.###")}).ToArray());
            return Task.CompletedTask;
        }));
        return window;
    }
}
