using System.Collections.Immutable;

namespace SE2ML;

public sealed record IngredientRun(Guid Recipe,int Batches);
public sealed record IngredientPlan(ImmutableArray<IngredientRun> Runs,ImmutableArray<RecipeIngredient> Missing)
{
    public bool CanCraft => Missing.IsEmpty;
}

public sealed partial class ModContext
{
    /// <summary>Expand a bill of materials in dependency order using explicitly selected recipes. No queues are edited.</summary>
    public IngredientPlan PlanIngredients(Guid item,decimal quantity,IReadOnlyDictionary<Guid,decimal> available,
        IReadOnlyDictionary<Guid,Guid> recipeByProduct) =>
        ExpandIngredients(RecipeCatalog,item,quantity,available,recipeByProduct);

    internal static IngredientPlan ExpandIngredients(RecipeCatalog catalog,Guid item,decimal quantity,
        IReadOnlyDictionary<Guid,decimal> available,IReadOnlyDictionary<Guid,Guid> recipeByProduct)
    {
        if(item==Guid.Empty || quantity<=0 || available.Values.Any(v=>v<0))
            throw new ArgumentException("Use positive demand and nonnegative stock.");
        var stock=available.ToDictionary();
        var active=new HashSet<Guid>();
        var runs=ImmutableArray.CreateBuilder<IngredientRun>();
        var missing=new Dictionary<Guid,decimal>();
        int budget=4096;
        void Need(Guid product,decimal amount)
        {
            if(--budget<0 || active.Count>=64) throw new InvalidOperationException("Ingredient expansion limit reached.");
            decimal taken=Math.Min(stock.GetValueOrDefault(product),amount);
            stock[product]=stock.GetValueOrDefault(product)-taken;
            decimal need=amount-taken;
            if(need==0) return;
            if(!recipeByProduct.TryGetValue(product,out var id))
            {
                missing[product]=missing.GetValueOrDefault(product)+need;
                return;
            }
            if(!active.Add(product)) throw new InvalidOperationException("Cyclic recipe dependency.");
            if(!catalog.Recipes.TryGetValue(id,out var recipe)) throw new ArgumentException("Unknown recipe.");
            decimal yield=recipe.Outputs.Where(o=>o.Item==product).Sum(o=>o.Amount);
            if(yield<=0) throw new ArgumentException("Recipe does not produce the selected item.");
            int batches=checked((int)decimal.Ceiling(need/yield));
            foreach(var input in recipe.Inputs) Need(input.Item,input.Amount*batches);
            foreach(var output in recipe.Outputs)
                stock[output.Item]=stock.GetValueOrDefault(output.Item)+output.Amount*batches;
            stock[product]-=need;
            runs.Add(new(id,batches));
            active.Remove(product);
        }
        Need(item,quantity);
        return new(runs.ToImmutable(),missing.Select(p=>new RecipeIngredient(p.Key,p.Value)).ToImmutableArray());
    }
}
