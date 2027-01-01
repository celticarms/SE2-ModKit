using SE2ML;
namespace RoutePilot;

public sealed class Entry : SE2Mod
{
    public static readonly ScriptSignature[] Commands = [
        new("RouteResume",""),
        new("RouteCount","n", 'n'),
        new("RouteNext","n", 'n'),
        new("RouteAdd","nnnnn"),
        new("RouteClear","n"),
        new("RouteReset","n"),
        new("RouteRun","n"),
    ];
    private IDisposable? registration;
    protected override void OnLoad()
    {
        registration=Api.RegisterScriptLibrary(Commands,call=>new Actions(call).Invoke());
    }
    protected override void OnUnload()=>registration?.Dispose();
}
