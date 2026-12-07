namespace FamilyBudget.Services;

// Plain logic of merging on the products page: the selection and the confirmation text.
public static class ProductMergeHelpers
{
    // Keeps only the selected ids that are still among the loaded products.
    public static HashSet<int> PruneSelection(IEnumerable<int> selected, IEnumerable<ProductUsageInfo> products)
    {
        var existing = products.Select(p => p.Id).ToHashSet();
        return selected.Where(existing.Contains).ToHashSet();
    }

    // Display only: the purchases that will move, from the counts as loaded.
    public static int MovingPurchases(IEnumerable<ProductUsageInfo> products, IReadOnlyCollection<int> sourceIds) =>
        products.Where(p => sourceIds.Contains(p.Id)).Sum(p => p.PurchaseCount);

    public static string ConfirmationText(string targetName, IReadOnlyList<string> sourceNames, int movingPurchases)
    {
        var purchases = movingPurchases == 1 ? "1 purchase" : $"{movingPurchases} purchases";
        var products = sourceNames.Count == 1 ? "Product" : "Products";
        var names = string.Join(", ", sourceNames.Select(Quote));

        return $"{purchases} will move to {Quote(targetName)}. {products} {names} will be deleted. "
            + $"{Quote(targetName)} keeps its category. This cannot be undone.";
    }

    private static string Quote(string name) => $"\"{name}\"";
}
