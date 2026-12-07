using System.Globalization;

namespace FamilyBudget.Services;

// Name is the plain category name, Label is the name indented by depth.
public record CategoryOption(int Id, string Name, string Label);

// Shared by the purchase pages (new purchase form and edit page).
public static class PurchaseFormHelpers
{
    // The tree as a flat list in display order, for a <select>.
    public static IReadOnlyList<CategoryOption> FlattenCategories(IReadOnlyList<CategoryNode> tree)
    {
        var result = new List<CategoryOption>();
        Flatten(tree, 0, result);
        return result;
    }

    public static string IdText(int id) => id.ToString(CultureInfo.InvariantCulture);

    public static int? ParseId(string? choice) =>
        int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    // The purchase list URL with the period (when there is one) and the corrected date
    // (when the service corrected it).
    public static string ListUrl(Period? period, DateOnly? correctedDate = null)
    {
        var parts = new List<string>();
        if (period is { } shown)
        {
            parts.Add(PeriodQuery.ToQuery(shown));
        }

        if (correctedDate is { } date)
        {
            parts.Add($"correctedDate={PeriodQuery.FormatDate(date)}");
        }

        return parts.Count == 0 ? "/purchases" : "/purchases?" + string.Join("&", parts);
    }

    public static string MessageFor(PurchaseError error) => error switch
    {
        PurchaseError.NoItems => "Add at least one item.",
        PurchaseError.EmptyProductName => "Enter a product name.",
        PurchaseError.InvalidPrice => "Price must have at most 2 decimal places and at most 8 digits before them.",
        PurchaseError.InvalidQuantity =>
            "Quantity must be greater than 0, with at most 3 decimal places and at most 7 digits before them.",
        PurchaseError.CategoryNotFound => "This category no longer exists. Choose another one.",
        PurchaseError.StoreNotFound => "This store no longer exists. Choose another one.",
        PurchaseError.BuyerNotInGroup => "This buyer is no longer a member of your group. Choose another one.",
        PurchaseError.InvalidPaymentMethod => "Choose a payment method.",
        _ => "The purchase could not be saved."
    };

    private static void Flatten(IReadOnlyList<CategoryNode> nodes, int depth, List<CategoryOption> result)
    {
        foreach (var node in nodes)
        {
            // Non-breaking spaces: ordinary leading spaces are trimmed inside <option>.
            result.Add(new CategoryOption(node.Id, node.Name, new string(' ', depth * 4) + node.Name));
            Flatten(node.Children, depth + 1, result);
        }
    }
}
