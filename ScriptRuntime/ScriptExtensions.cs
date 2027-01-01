namespace SE2ML;

internal sealed partial class GameplayWorld
{
    internal override ModContext Context => api;
    internal override BlockProgram Program => host;
    internal override long GridId => grid;
    internal override ScriptStation? Station => station;
    internal override int Priority {get=>priority;set=>priority=value;}
}
