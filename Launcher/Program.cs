using System.Diagnostics;
using SE2ML.Hosting;

// Only the retail game loads SE2ML. This process exits immediately after launch.
var folder = AppContext.BaseDirectory;
var log = Path.Combine(folder, "SE2ML.Play.log");
bool checkOnly = args is ["--check", ..];
bool scripted = checkOnly || args is ["--script"];
if (checkOnly) args = args[1..];
try
{
    var game = File.ReadAllText(Path.Combine(folder, "Game2.txt")).Trim();
    var exe = Path.Combine(game, "SpaceEngineers2.exe");
    var plugin = Path.Combine(folder, "SE2ML.Native.dll");
    if (!Path.IsPathFullyQualified(game) || !File.Exists(exe) ||
        !File.Exists(Path.Combine(game, "SpaceEngineers2.runtimeconfig.json")))
        throw new InvalidOperationException("Set Game2.txt to the full path of the installed SE2 Game2 directory.");
    if (plugin.Contains(';') || !File.Exists(plugin) || !File.Exists(Path.Combine(folder, "SE2ML.dll")) ||
        !File.Exists(Path.Combine(folder, "SE2ML.ScriptRuntime.dll")) ||
        !File.Exists(Path.Combine(folder, "SE2ML.Loader.dll")))
        throw new InvalidOperationException("Run this launcher beside the SE2ML plugin and loader in a folder without semicolons.");
    if (!checkOnly && Process.GetProcessesByName("SpaceEngineers2").Length != 0)
        throw new InvalidOperationException("SE2 is already running. Close it before starting another session.");
    var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = game };
    start.Environment.Remove("DOTNET_STARTUP_HOOKS");
    start.Environment.Remove("SE2ML_REFINERY_TEST");
    start.Environment["SteamAppId"] = start.Environment["SteamGameId"] = "1133870";
    start.ArgumentList.Add("-plugins:" + plugin);
    // A local project is an explicit choice for this launch. Workshop-backed saves
    // can mount the same project independently, so never infer it from subscriptions.
    if (args is ["--local-project", var project])
    {
        if (!Path.IsPathFullyQualified(project) || !File.Exists(project) ||
            !Path.GetExtension(project).Equals(".vrgproj", StringComparison.OrdinalIgnoreCase) ||
            project.Contains(';') || game.Contains(';'))
            throw new ArgumentException("Choose one installed local .vrgproj by full path without semicolons.");
        var root = Path.GetFullPath(Path.Combine(game, ".."));
        var gameData = Path.Combine(root, "GameData");
        var engineData = Path.Combine(root, "VRage", "GameData");
        if (!Directory.Exists(gameData) || !Directory.Exists(engineData))
            throw new DirectoryNotFoundException("The GameData or VRage game data directory is missing.");
        start.ArgumentList.Add("-startupTag:HUB");
        start.ArgumentList.Add("-projectPaths:" + Path.GetFullPath(project));
        start.ArgumentList.Add("-globalProjectDirs:" + gameData + ";" + engineData);
    }
    else if (args is not ([] or ["--script"]))
        throw new ArgumentException("Expected no arguments or --local-project followed by a .vrgproj path.");
    var runtime = Net10Runtime.Configure(start);
    File.WriteAllText(log, $"{DateTime.UtcNow:O} Requested .NET {runtime} for {exe}{Environment.NewLine}");
    if (checkOnly)
    {
        File.AppendAllLines(log, start.ArgumentList);
        return 0;
    }
    using var process = Process.Start(start) ?? throw new InvalidOperationException("SE2 could not start.");
    File.AppendAllText(log, $"Started SE2 pid={process.Id}{Environment.NewLine}");
    return 0;
}
catch (Exception e)
{
    try { File.WriteAllText(log, $"{DateTime.UtcNow:O} {e.Message}"); }
    catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException) { }
    if (!scripted) MessageBox.Show(e.Message, "SE2ML launch failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
    return 1;
}
