using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace SE2ML;

/// <summary>Live host identity. Instance changes on every activation, including hot reload.</summary>
public sealed record ModDebugInfo(Guid Instance,int ProcessId,Version Runtime,bool Attached,long? WorldId);

public sealed partial class ModContext
{
    private readonly Guid debugInstance=Guid.NewGuid();

    /// <summary>Get debugger attachment, runtime, game process ID and current world ID without stopping simulation.</summary>
    public ModDebugInfo DebugInfo => new(debugInstance,Environment.ProcessId,Environment.Version,Debugger.IsAttached,World?.Id);

    /// <summary>Log a trace with the calling source file, member and line. Omits the developer's directory.</summary>
    public void Trace(string message,[CallerMemberName]string member="",[CallerFilePath]string file="",[CallerLineNumber]int line=0) =>
        Log($"{Path.GetFileName(file)}:{line} {member} [{debugInstance:N}] {message}");
}
