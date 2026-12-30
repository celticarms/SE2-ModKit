using System.Diagnostics;

namespace SE2ML.Hosting;

// Both the standalone launcher and Transfer start the retail apphost directly.
// LatestMajor has no upper bound, so check BOTH shared frameworks first.
public static class Net10Runtime
{
    public static string Configure(ProcessStartInfo start, string? root = null)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (start.UseShellExecute) throw new InvalidOperationException("SE2 needs a private process environment.");
        root = Path.GetFullPath(root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
        var core = Latest(root, "Microsoft.NETCore.App", "coreclr.dll");
        Latest(root, "Microsoft.WindowsDesktop.App", "PresentationFramework.dll");
        if (!File.Exists(Path.Combine(root, "host", "fxr", core, "hostfxr.dll")))
            throw new InvalidOperationException($"Missing the x64 .NET host for {core} under {root}.");

        start.Environment["DOTNET_ROOT_X64"] = root;
        start.Environment["DOTNET_ROLL_FORWARD"] = "LatestMajor";
        start.Environment.Remove("DOTNET_ROLL_FORWARD_TO_PRERELEASE");
        start.Environment.Remove("DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX");
        return core;
    }

    private static string Latest(string root, string framework, string required)
    {
        var path = Path.Combine(root, "shared", framework);
        Version? max = null;
        if (Directory.Exists(path))
            foreach (var dir in Directory.EnumerateDirectories(path))
                if (Version.TryParse(Path.GetFileName(dir), out var v) && v.Build >= 0 &&
                    v.Revision < 0 && (max == null || v > max))
                    max = v;
        if (max is { Major: > 10 })
            throw new InvalidOperationException($"{framework} would select {max}. Choose stock launch or a .NET root whose latest stable desktop and core runtimes are 10.");
        if (max is not { Major: 10 } || !File.Exists(Path.Combine(path, max.ToString(), required)))
            throw new InvalidOperationException($"The .NET 10 x64 Desktop Runtime is required. Missing {framework} 10 under {root}.");
        return max.ToString();
    }
}
