using FamilyBudget.Services;

namespace FamilyBudget.Tests;

// Plain unit tests: no database needed.
public class ProductMergeHelpersTests
{
    private static readonly ProductUsageInfo[] Products =
    [
        new(1, "bread", null, 4),
        new(2, "bread rye", 7, 2),
        new(3, "bread white", null, 0),
        new(4, "milk", 3, 5)
    ];

    [Fact]
    public void PruneSelection_DropsIdsThatNoLongerExist()
    {
        var pruned = ProductMergeHelpers.PruneSelection([1, 3, 99, 100], Products);

        Assert.Equal([1, 3], pruned.Order());
    }

    [Fact]
    public void MovingPurchases_SumsSourcesOnly()
    {
        // Target 1 (4 purchases) is not among the sources and does not count.
        Assert.Equal(7, ProductMergeHelpers.MovingPurchases(Products, [2, 3, 4]));
    }

    [Fact]
    public void ConfirmationText_SeveralSources()
    {
        var text = ProductMergeHelpers.ConfirmationText("bread", ["bread rye", "bread white"], 2);

        Assert.Equal(
            "2 purchases will move to \"bread\". Products \"bread rye\", \"bread white\" will be deleted. "
            + "\"bread\" keeps its category. This cannot be undone.",
            text);
    }

    [Fact]
    public void ConfirmationText_OneSourceOnePurchase_Singular()
    {
        var text = ProductMergeHelpers.ConfirmationText("milk", ["milk 3.2%"], 1);

        Assert.Equal(
            "1 purchase will move to \"milk\". Product \"milk 3.2%\" will be deleted. "
            + "\"milk\" keeps its category. This cannot be undone.",
            text);
    }

    [Fact]
    public void ConfirmationText_NoPurchases_SaysZero()
    {
        var text = ProductMergeHelpers.ConfirmationText("eggs", ["egg"], 0);

        Assert.StartsWith("0 purchases will move to \"eggs\".", text);
    }
}
