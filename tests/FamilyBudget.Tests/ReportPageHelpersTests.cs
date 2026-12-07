using FamilyBudget.Services;

namespace FamilyBudget.Tests;

// Plain unit tests: no database needed.
public class ReportPageHelpersTests
{
    // ---------- Quick periods ----------

    [Theory]
    // Mid-month.
    [InlineData("2026-05-17", "2026-05-01", "2026-05-31", "2026-04-01", "2026-04-30")]
    // 1 January: last month is December of the previous year.
    [InlineData("2026-01-01", "2026-01-01", "2026-01-31", "2025-12-01", "2025-12-31")]
    // 31 March: last month is February with 28 days ...
    [InlineData("2026-03-31", "2026-03-01", "2026-03-31", "2026-02-01", "2026-02-28")]
    // ... or 29 days in a leap year.
    [InlineData("2024-03-31", "2024-03-01", "2024-03-31", "2024-02-01", "2024-02-29")]
    public void QuickPeriods_FromToday(
        string today, string thisFrom, string thisTo, string lastFrom, string lastTo)
    {
        var day = DateOnly.Parse(today);

        Assert.Equal(new Period(DateOnly.Parse(thisFrom), DateOnly.Parse(thisTo)), ReportPageHelpers.ThisMonth(day));
        Assert.Equal(new Period(DateOnly.Parse(lastFrom), DateOnly.Parse(lastTo)), ReportPageHelpers.LastMonth(day));
        Assert.Equal(
            new Period(new DateOnly(day.Year, 1, 1), new DateOnly(day.Year, 12, 31)),
            ReportPageHelpers.ThisYear(day));
    }

    // ---------- Labels ----------

    [Fact]
    public void Label_ForEachKind()
    {
        Assert.Equal("еда", ReportPageHelpers.Label(Category(1, "еда", 0)));
        Assert.Equal("(directly)", ReportPageHelpers.Label(Direct(1, 2)));
        Assert.Equal("No category", ReportPageHelpers.Label(NoCategory(0)));
    }

    // ---------- Visible rows ----------

    private static ReportRow Category(int id, string name, int count, params ReportRow[] children) =>
        new(ReportRowKind.Category, id, name, count, count, null, null, children);

    private static ReportRow Direct(int id, int count) =>
        new(ReportRowKind.Direct, id, "", count, count, null, null, []);

    private static ReportRow NoCategory(int count) =>
        new(ReportRowKind.NoCategory, null, "", count, count, null, null, []);

    // food (5)
    //   dairy (3)
    //     cheese (3)
    //     milk (0)
    //   bread (0)
    //   (directly) (2)
    // pets (0)
    //   cat food (0)
    // home (1)
    // No category (0)
    private static readonly IReadOnlyList<ReportRow> Tree =
    [
        Category(1, "food", 5,
            Category(2, "dairy", 3,
                Category(3, "cheese", 3),
                Category(4, "milk", 0)),
            Category(5, "bread", 0),
            Direct(1, 2)),
        Category(6, "pets", 0,
            Category(7, "cat food", 0)),
        Category(8, "home", 1),
        NoCategory(0)
    ];

    private static List<(string Label, int Depth, bool HasToggle, bool IsExpanded)> Describe(
        IReadOnlyList<VisibleRow> rows) =>
        rows.Select(r => (ReportPageHelpers.Label(r.Row), r.Depth, r.HasToggle, r.IsExpanded)).ToList();

    [Fact]
    public void VisibleRows_NothingExpanded_OnlyTopLevel()
    {
        var rows = ReportPageHelpers.VisibleRows(Tree, new HashSet<int>(), hideEmpty: false);

        Assert.Equal(
            [
                ("food", 0, true, false),
                ("pets", 0, true, false),
                ("home", 0, false, false),
                ("No category", 0, false, false)
            ],
            Describe(rows));
    }

    [Fact]
    public void VisibleRows_ParentExpanded_ShowsChildrenWithDepth()
    {
        var rows = ReportPageHelpers.VisibleRows(Tree, new HashSet<int> { 1, 2 }, hideEmpty: false);

        Assert.Equal(
            [
                ("food", 0, true, true),
                ("dairy", 1, true, true),
                ("cheese", 2, false, false),
                ("milk", 2, false, false),
                ("bread", 1, false, false),
                ("(directly)", 1, false, false),
                ("pets", 0, true, false),
                ("home", 0, false, false),
                ("No category", 0, false, false)
            ],
            Describe(rows));
    }

    [Fact]
    public void VisibleRows_OnlyGrandparentExpanded_GrandchildNotShown()
    {
        var rows = ReportPageHelpers.VisibleRows(Tree, new HashSet<int> { 1 }, hideEmpty: false);

        var labels = rows.Select(r => ReportPageHelpers.Label(r.Row)).ToList();
        Assert.Contains("dairy", labels);
        Assert.DoesNotContain("cheese", labels);
        Assert.DoesNotContain("milk", labels);
        Assert.Equal((true, false), (rows.Single(r => r.Row.CategoryId == 2).HasToggle,
            rows.Single(r => r.Row.CategoryId == 2).IsExpanded));
    }

    [Fact]
    public void VisibleRows_HideEmpty_RemovesRowAndSubtree()
    {
        // A row with purchases whose amounts sum to 0 stays visible.
        var zeroSum = new ReportRow(ReportRowKind.Category, 9, "returns", 0m, 2, null, null, []);
        IReadOnlyList<ReportRow> tree = [.. Tree.Take(3), zeroSum, Tree[^1]];
        var everything = ReportPageHelpers.ExpandableIds(tree);

        var rows = ReportPageHelpers.VisibleRows(tree, everything, hideEmpty: true);

        Assert.Equal(
            [
                ("food", 0, true, true),
                ("dairy", 1, true, true),
                ("cheese", 2, false, false),
                ("(directly)", 1, false, false),
                ("home", 0, false, false),
                ("returns", 0, false, false)
            ],
            Describe(rows));
    }

    [Fact]
    public void VisibleRows_AllChildrenHidden_NoToggle()
    {
        IReadOnlyList<ReportRow> tree =
        [
            Category(1, "food", 2,
                Category(2, "dairy", 0),
                Direct(1, 2)),
            Category(3, "pets", 1,
                Category(4, "cat food", 0))
        ];

        var rows = ReportPageHelpers.VisibleRows(tree, new HashSet<int> { 1, 3 }, hideEmpty: true);

        // "pets" keeps purchases (here: direct ones without a Direct row in this hand-made tree),
        // but its only child is empty: no toggle, nothing below it.
        Assert.Equal(
            [
                ("food", 0, true, true),
                ("(directly)", 1, false, false),
                ("pets", 0, false, false)
            ],
            Describe(rows));
    }

    [Fact]
    public void ExpandableIds_AllCategoriesWithChildren()
    {
        Assert.Equal([1, 2, 6], ReportPageHelpers.ExpandableIds(Tree).Order());
    }
}
