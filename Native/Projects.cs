using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Project;
using Keen.VRage.Core.Services;
using Keen.VRage.Core.Services.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private void OpenProjects()
    {
        ProjectAccess.Clear();
        try
        {
            var content=LocalTextReader.ContentRoot;
            if(Directory.Exists(content)) ProjectAccess.Content=content;
            var manager=Singleton<VRageCore>.Instance.Engine.FirstOrDefault<IProjectManager>();
            if(manager==null) return;
            var projects=manager.LoadedProjects.Where(p=>p.Data.Type==ProjectType.Mod).ToArray();
            var dependencies=projects.SelectMany(p=>p.Data.ProjectDependencies ?? []).Select(d=>d.Guid).ToHashSet();
            var arbiter=Singleton<VRageCore>.Instance.Engine.FirstOrDefault<IUGCArbiterService>();
            ModMetadata[] metadata=[];
            try
            {
                if(arbiter!=null && projects.Length!=0) metadata=arbiter.ListMods(false).ToArray();
            }
            catch(Exception e) { Report(e); }
            var mods=new List<SessionMod>();
            foreach(var project in projects)
            {
                try
                {
                    var data=project.Data;
                    var id=data.ProjectID;
                    // Limit the session list to mounted projects. Use the cached catalog only for identity.
                    var matches=metadata.Where(m=>m.ProjectID.Guid==id.Guid && m.Version==data.Version)
                        .Select(m=>m.Id).Distinct().Take(2).ToArray();
                    UGCItemId? external=matches.Length==1 ? matches[0] : null;
                    ulong number=0;
                    if(external is { IsExternal:true } item)
                    {
                        try { number=arbiter?.TryGetServiceByName(item.ServiceName)?.UGCItemToServiceId(item) ?? 0; }
                        catch(Exception e) { Report(e); }
                    }
                    string? path=null;
                    try
                    {
                        var folder=VRageProjectCommon.GetProjectFolder(project);
                        if(Path.IsPathFullyQualified(folder) && Directory.Exists(folder)) path=Path.GetFullPath(folder);
                    }
                    catch(Exception ex) { Report(ex); }
                    string service=external?.ServiceName.ToString() ?? "Local";
                    var key=id.Guid.ToString("D");
                    mods.Add(new(key,data.Name ?? key,service,data.Version)
                    {
                        IsProject=true,ProjectId=id.Guid,PublishedId=external?.Id,WorkshopId=number,
                        DirectoryPath=path,IsDependency=dependencies.Contains(id.Guid)
                    });
                }
                catch(Exception ex) { Report(ex); }
            }
            ProjectAccess.Projects=mods.ToArray();
        }
        catch(Exception error) { LoaderRuntime.Log($"Mounted mods unavailable: {error.Message}"); }
    }
}
