namespace FamilyBudget.Services;

// Plain logic of the products page: category paths and the name filter.
public static class ProductListHelpers
{
    private const string PathSeparator = " / ";

    // Category id → its full path from the root, e.g. "еда / молочное".
    public static IReadOnlyDictionary<int, string> CategoryPaths(IReadOnlyList<CategoryNode> tree)
    {
        var result = new Dictionary<int, string>();
        AddPaths(tree, null, result);
        return result;
    }

    // "" for a product without a category, or for a category that is not in the tree.
    public static string PathOf(IReadOnlyDictionary<int, string> paths, int? categoryId) =>
        categoryId is { } id && paths.TryGetValue(id, out var path) ? path : "";

    // Product names are stored normalized, so normalizing the filter is enough to make
    // case and extra whitespace irrelevant. An empty filter matches every product.
    public static bool MatchesFilter(string productName, string? filter)
    {
        var normalized = NameNormalizer.Normalize(filter);
        return normalized.Length == 0 || productName.Contains(normalized, StringComparison.Ordinal);
    }

    private static void AddPaths(IReadOnlyList<CategoryNode> nodes, string? parentPath, Dictionary<int, string> result)
    {
        foreach (var node in nodes)
        {
            var path = parentPath is null ? node.Name : parentPath + PathSeparator + node.Name;
            result[node.Id] = path;
            AddPaths(node.Children, path, result);
        }
    }
}
