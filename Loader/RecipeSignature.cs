namespace SE2ML;

// A stopped converter alone is not proof of completion. Look for a unique
// recipe with both consumption and output in the same inventory signal.
internal sealed record RecipeSignature(Guid Id, Guid[] Inputs, Guid[] Outputs)
{
    internal static Guid? Match(InventoryChange[] changes, int input, int output, IEnumerable<RecipeSignature> recipes)
    {
        if (!changes.Any(c => c.Inventory.Index == output && c.Delta > 0)) return null;
        var used = changes.Where(c => c.Inventory.Index == input && c.Delta < 0).Select(c => c.Item).ToHashSet();
        if (used.Count == 0) return null;
        var made = changes.Where(c => c.Inventory.Index == output && c.Delta > 0).Select(c => c.Item).ToHashSet();
        Guid? match = null;
        foreach (var recipe in recipes)
        {
            if (!used.SetEquals(recipe.Inputs) || !made.SetEquals(recipe.Outputs)) continue;
            if (match.HasValue) return null;
            match = recipe.Id;
        }
        return match;
    }
}
