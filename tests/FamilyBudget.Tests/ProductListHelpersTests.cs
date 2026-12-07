using FamilyBudget.Services;

namespace FamilyBudget.Tests;

// Plain unit tests: no database needed.
public class ProductListHelpersTests
{
    // еда
    // ├─ молочное
    // │  └─ сыры
    // └─ хлеб
    // бытовое
    private static readonly IReadOnlyList<CategoryNode> Tree =
    [
        new CategoryNode(1, "еда",
        [
            new CategoryNode(2, "молочное", [new CategoryNode(3, "сыры", [])]),
            new CategoryNode(4, "хлеб", [])
        ]),
        new CategoryNode(5, "бытовое", [])
    ];

    [Theory]
    [InlineData(1, "еда")]
    [InlineData(5, "бытовое")]
    public void CategoryPaths_RootCategory_IsItsName(int categoryId, string expected)
    {
        var paths = ProductListHelpers.CategoryPaths(Tree);

        Assert.Equal(expected, ProductListHelpers.PathOf(paths, categoryId));
    }

    [Theory]
    [InlineData(2, "еда / молочное")]
    [InlineData(3, "еда / молочное / сыры")]
    [InlineData(4, "еда / хлеб")]
    public void CategoryPaths_NestedCategory_IsFullPathWithSlashes(int categoryId, string expected)
    {
        var paths = ProductListHelpers.CategoryPaths(Tree);

        Assert.Equal(expected, ProductListHelpers.PathOf(paths, categoryId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(999)]
    public void PathOf_NoCategoryOrMissingId_IsEmpty(int? categoryId)
    {
        var paths = ProductListHelpers.CategoryPaths(Tree);

        Assert.Equal("", ProductListHelpers.PathOf(paths, categoryId));
    }

    [Theory]
    [InlineData("молоко 3,2%", "МОЛ")]
    [InlineData("молоко 3,2%", "  мол  ")]
    [InlineData("молоко 3,2%", "Молоко   3")]
    [InlineData("молоко 3,2%", "\tКО 3,2% ")]
    [InlineData("молоко 3,2%", "молоко 3,2%")]
    public void MatchesFilter_IgnoresCaseAndExtraSpaces(string productName, string filter)
    {
        Assert.True(ProductListHelpers.MatchesFilter(productName, filter));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MatchesFilter_EmptyFilter_MatchesAll(string? filter)
    {
        Assert.True(ProductListHelpers.MatchesFilter("хлеб", filter));
        Assert.True(ProductListHelpers.MatchesFilter("молоко 3,2%", filter));
    }

    [Theory]
    [InlineData("хлеб", "мол")]
    [InlineData("молоко 3,2%", "молоко3")]
    [InlineData("молоко 3,2%", "кефир")]
    public void MatchesFilter_NoMatch_ReturnsFalse(string productName, string filter)
    {
        Assert.False(ProductListHelpers.MatchesFilter(productName, filter));
    }
}
