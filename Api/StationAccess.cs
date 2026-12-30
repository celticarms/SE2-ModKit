namespace SE2ML;

public sealed record RecipeOutput(Guid Recipe, Guid Item, string Name, decimal Units);
public sealed record CraftState(RecipeOutput[] Recipes, int Waiting, bool Active, bool Accepted);
public sealed record PanelState(string Name, string Mode, string Text, bool Restored);

public static class StationAccess
{
    internal static Func<long,Guid?,int,bool,Task<CraftState>>? Craft;
    internal static Func<long,int,string?,bool,string?,Task<PanelState>>? Panel;

    public static Task<CraftState> ReadCraftingAsync(this ModContext context,long block) =>
        Handler()(block,null,0,false);
    public static Task<CraftState> QueueIfIdleAsync(this ModContext context,long block,Guid recipe,int batches,bool trial=false)
    {
        if (batches is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(batches));
        return context.WhileActive(() => Handler()(block,recipe,batches,trial));
    }
    private static Func<long,Guid?,int,bool,Task<CraftState>> Handler() =>
        Volatile.Read(ref Craft) ?? throw new InvalidOperationException("No server session");

    public static Task<PanelState> PanelAsync(this ModContext context,long block,int index,string? text=null,bool restore=false,string? ownerPrefix=null) =>
        context.WhileActive(() => (Volatile.Read(ref Panel) ?? throw new InvalidOperationException("No server session"))(block,index,text,restore,ownerPrefix));
}
