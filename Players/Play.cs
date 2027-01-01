using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static class Play
{
    [STAThread]
    static int Main(string[] args)
    {
        bool check = args.Length == 2 && args[0] == "--check";
        try {
            var home = AppDomain.CurrentDomain.BaseDirectory;
            var setting = Path.Combine(home, "GamePath.txt");
            var game = check ? args[1] : File.Exists(setting) ? File.ReadAllText(setting).Trim() :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Steam\steamapps\common\SpaceEngineers2\Game2\SpaceEngineers2.exe");
            if (!check && !File.Exists(game)) {
                using (var picker = new OpenFileDialog { Title="Locate SE2 in your Steam library",
                    Filter="Space Engineers 2|SpaceEngineers2.exe" }) {
                    if (picker.ShowDialog()!=DialogResult.OK) return 0;
                    game=picker.FileName;
                }
            }
            if (!Path.IsPathRooted(game) || !File.Exists(game) ||
                !Path.GetFileName(game).Equals("SpaceEngineers2.exe",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Select SpaceEngineers2.exe in Game2.");
            if ((home+game).Contains(";")) throw new IOException("Choose paths without semicolons.");
            foreach (string dll in new[]{"SE2ML.Native.dll","SE2ML.Loader.dll","SE2ML.ScriptRuntime.dll","SE2ML.dll"})
                if (!File.Exists(Path.Combine(home,dll))) throw new IOException("Extract the complete Player ZIP. Missing "+dll);
            var mods=Directory.CreateDirectory(Path.Combine(home,"Mods"));
            if(File.Exists(Path.Combine(mods.FullName,"sources.json")))
                throw new IOException("Developer source overrides are not supported. Use a clean Player folder.");
            bool safe=args.Contains("--safe") || File.Exists(Path.Combine(home,"Session.active"));
            var projects=safe?new FileInfo[0]:Directory.CreateDirectory(Path.Combine(home,"ContentMods")).GetFiles("*.vrgproj",SearchOption.AllDirectories);
            if (projects.Length>1) throw new IOException("Keep only one built content project in ContentMods.");
            var dir=Path.GetDirectoryName(game);
            var start=new ProcessStartInfo(game) { UseShellExecute=false, WorkingDirectory=dir,
                Arguments="\"-plugins:"+Path.Combine(home,"SE2ML.Native.dll")+"\"" };
            start.EnvironmentVariables.Remove("DOTNET_STARTUP_HOOKS");
            start.EnvironmentVariables["SE2ML_SAFE_MODE"]=safe?"1":"0";
            start.EnvironmentVariables.Remove("SE2ML_REFINERY_TEST");
            start.EnvironmentVariables["SteamAppId"]=start.EnvironmentVariables["SteamGameId"]="1133870";
            if (projects.Length==1) {
                var project=projects[0];
                if(project.FullName.Contains(";")) throw new IOException("Remove semicolons from project path.");
                foreach(var file in new[]{"contentcache.vrb","definitionsets.vrb"})
                    if(new FileInfo(Path.Combine(project.DirectoryName,"Content",file)).Length==0)
                        throw new IOException("Incomplete content project.");
                var root=Directory.GetParent(dir).FullName;
                start.Arguments+=" -startupTag:HUB \"-projectPaths:"+project.FullName+
                    "\" \"-globalProjectDirs:"+root+"\\GameData;"+root+"\\VRage\\GameData\"";
            }
            if(check) return 0;
            using(var gate=new FileStream(Path.Combine(home,"Manager.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){}
            if(Process.GetProcessesByName("SpaceEngineers2").Length!=0)throw new IOException("Close SE2 before launching.");
            var names=mods.GetFiles("*.mod.dll").Where(f=>!File.Exists(Path.Combine(mods.FullName,f.Name.Substring(0,f.Name.Length-8)+".disabled"))).Concat(projects).Select(f=>f.Name).ToArray();
            if(MessageBox.Show("Start "+game+"?\n\n"+(safe?"Safe mode. All startup mods and content skipped.":names.Length==0?"No mods enabled.":string.Join("\n",names))+
                "\n\nMods can run code with your account's permissions. Only load trusted files. Use a backup save.",
                "SE2 ModKit Player", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 0;
            if(!File.Exists(setting) || File.ReadAllText(setting).Trim()!=game) File.WriteAllText(setting,game);
            Process.Start(start);
            return 0;
        } catch(Exception ex) {
            if(!check)MessageBox.Show(ex.Message,"SE2 ModKit Player");
            return 1;
        }
    }
}
