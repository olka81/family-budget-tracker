using FamilyBudget.Data;
using FamilyBudget.Models;
using FamilyBudget.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FamilyBudget.Tests;

// Each test creates its own group, categories, products and purchases.
public class ReportServiceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateOnly Day = new(2026, 3, 15);

    private readonly ReportService _service = new(fixture.DbFactory);
    private readonly TestData _data = new(fixture.DbFactory);

    private async Task<(int GroupId, int UserId)> CreateUserInNewGroupAsync(string groupName)
    {
        var group = await _data.CreateGroupAsync(groupName);
        var user = await _data.CreateUserAsync(group.Id);
        return (group.Id, user.Id);
    }

    // A purchase with the given amounts; the other fields do not matter for the report.
    private async Task AddPurchaseAsync(
        int groupId, int userId, int productId, decimal price, decimal quantity = 1m, DateOnly? date = null)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();

        db.Purchases.Add(new Purchase
        {
            FamilyGroupId = groupId,
            UserId = userId,
            ProductId = productId,
            Price = price,
            Quantity = quantity,
            Date = date ?? Day
        });
        await db.SaveChangesAsync();
    }

    // A product in the category (or without one) with one purchase.
    private async Task SpendAsync(
        int groupId, int userId, int? categoryId, decimal price, decimal quantity = 1m, DateOnly? date = null)
    {
        var product = await _data.CreateProductAsync(groupId, $"product {Guid.NewGuid():N}", categoryId);
        await AddPurchaseAsync(groupId, userId, product.Id, price, quantity, date);
    }

    private Task<CategoryReport> ReportForDayAsync(int userId) =>
        _service.GetCategoryReportAsync(userId, Day, Day);

    private static IEnumerable<ReportRow> AllRows(IEnumerable<ReportRow> rows) =>
        rows.SelectMany(r => AllRows(r.Children).Prepend(r));

    private static ReportRow CategoryRow(CategoryReport report, int categoryId) =>
        AllRows(report.Rows).Single(r => r.Kind == ReportRowKind.Category && r.CategoryId == categoryId);

    // ---------- Tree ----------

    [Fact]
    public async Task Report_NoPurchases_WholeTreeWithZeros_SharesNull()
    {
        var group = await _data.CreateGroupWithDefaultCategoriesAsync("Group for empty report");
        var user = await _data.CreateUserAsync(group.Id);
        var categories = await _data.GetCategoriesAsync(group.Id);

        var report = await _service.GetCategoryReportAsync(user.Id, Day, Day.AddDays(30));

        Assert.Equal(ReportStatus.Ok, report.Status);
        Assert.Equal(0m, report.Total);
        Assert.Equal(0, report.PurchaseCount);

        var rows = AllRows(report.Rows).ToList();
        Assert.Equal(
            categories.Select(c => c.Id).Order(),
            rows.Where(r => r.Kind == ReportRowKind.Category).Select(r => r.CategoryId!.Value).Order());
        Assert.DoesNotContain(rows, r => r.Kind == ReportRowKind.Direct);
        Assert.All(rows, r =>
        {
            Assert.Equal(0m, r.Total);
            Assert.Equal(0, r.PurchaseCount);
            Assert.Null(r.ShareOfTotal);
            Assert.Null(r.ShareOfParent);
        });

        // 8 top-level categories, then "No category".
        Assert.Equal(9, report.Rows.Count);
        Assert.Equal(ReportRowKind.NoCategory, report.Rows[^1].Kind);
        Assert.Null(report.Rows[^1].CategoryId);

        // Every category row has its own category's children, in the tree's shape.
        foreach (var row in rows.Where(r => r.Kind == ReportRowKind.Category))
        {
            Assert.Equal(
                categories.Where(c => c.ParentId == row.CategoryId).Select(c => c.Id).Order(),
                row.Children.Select(c => c.CategoryId!.Value).Order());
        }
    }

    [Fact]
    public async Task Report_LeafPurchase_RollsUpToEveryAncestor()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for roll-up");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var dairy = await _data.CreateCategoryAsync(groupId, "Dairy", food.Id);
        var cheese = await _data.CreateCategoryAsync(groupId, "Cheese", dairy.Id);
        var bread = await _data.CreateCategoryAsync(groupId, "Bread", food.Id);
        var pets = await _data.CreateCategoryAsync(groupId, "Pets");
        await SpendAsync(groupId, userId, cheese.Id, 10.00m);

        var report = await ReportForDayAsync(userId);

        foreach (var id in new[] { food.Id, dairy.Id, cheese.Id })
        {
            var row = CategoryRow(report, id);
            Assert.Equal(10.00m, row.Total);
            Assert.Equal(1, row.PurchaseCount);
        }

        foreach (var id in new[] { bread.Id, pets.Id })
        {
            var row = CategoryRow(report, id);
            Assert.Equal(0m, row.Total);
            Assert.Equal(0, row.PurchaseCount);
        }

        Assert.Equal("Cheese", CategoryRow(report, cheese.Id).Name);
        Assert.DoesNotContain(AllRows(report.Rows), r => r.Kind == ReportRowKind.Direct);
        Assert.Equal(10.00m, report.Total);
        Assert.Equal(1, report.PurchaseCount);
    }

    [Fact]
    public async Task Report_DirectAndChildPurchases_DirectRowLast_TotalIsSum()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for direct row");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var dairy = await _data.CreateCategoryAsync(groupId, "Dairy", food.Id);
        var bread = await _data.CreateCategoryAsync(groupId, "Bread", food.Id);

        // The direct spending is the largest, but its row still comes last.
        await SpendAsync(groupId, userId, food.Id, 20.00m);
        await SpendAsync(groupId, userId, food.Id, 1.00m);
        await SpendAsync(groupId, userId, dairy.Id, 7.00m);

        var report = await ReportForDayAsync(userId);

        var foodRow = CategoryRow(report, food.Id);
        Assert.Equal(28.00m, foodRow.Total);
        Assert.Equal(3, foodRow.PurchaseCount);
        Assert.Equal(
            [
                (ReportRowKind.Category, (int?)dairy.Id, 7.00m, 1),
                (ReportRowKind.Category, (int?)bread.Id, 0m, 0),
                (ReportRowKind.Direct, (int?)food.Id, 21.00m, 2)
            ],
            foodRow.Children.Select(c => (c.Kind, c.CategoryId, c.Total, c.PurchaseCount)));
        Assert.Equal("", foodRow.Children[^1].Name);
        Assert.Empty(foodRow.Children[^1].Children);
    }

    [Fact]
    public async Task Report_NoDirectRow_WithoutDirectPurchases_OrForLeaf()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group without direct rows");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var dairy = await _data.CreateCategoryAsync(groupId, "Dairy", food.Id);
        var pets = await _data.CreateCategoryAsync(groupId, "Pets");
        await SpendAsync(groupId, userId, dairy.Id, 3.00m);
        await SpendAsync(groupId, userId, pets.Id, 5.00m);

        var report = await ReportForDayAsync(userId);

        // A category with subcategories but no direct purchases.
        Assert.Equal([dairy.Id], CategoryRow(report, food.Id).Children.Select(c => c.CategoryId!.Value));
        // Leaves with purchases: no children at all.
        Assert.Empty(CategoryRow(report, dairy.Id).Children);
        Assert.Empty(CategoryRow(report, pets.Id).Children);
        Assert.DoesNotContain(AllRows(report.Rows), r => r.Kind == ReportRowKind.Direct);
    }

    [Fact]
    public async Task Report_NoCategory_IncludesNegativeDiscount_AlwaysLastAtTopLevel()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for no category");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var discount = await _data.CreateProductAsync(groupId, "скидка", null);
        await SpendAsync(groupId, userId, food.Id, 5.00m);
        await SpendAsync(groupId, userId, null, 100.00m);
        await AddPurchaseAsync(groupId, userId, discount.Id, -3.00m);

        // A second day with only the discount: the row is negative.
        var nextDay = Day.AddDays(1);
        await AddPurchaseAsync(groupId, userId, discount.Id, -3.00m, date: nextDay);

        var report = await ReportForDayAsync(userId);

        var last = report.Rows[^1];
        Assert.Equal(ReportRowKind.NoCategory, last.Kind);
        Assert.Equal(97.00m, last.Total);
        Assert.Equal(2, last.PurchaseCount);
        Assert.True(last.Total > CategoryRow(report, food.Id).Total);
        Assert.Equal(102.00m, report.Total);
        Assert.Equal(3, report.PurchaseCount);

        var negative = await _service.GetCategoryReportAsync(userId, nextDay, nextDay);

        Assert.Equal(-3.00m, negative.Rows[^1].Total);
        Assert.Equal(ReportRowKind.NoCategory, negative.Rows[^1].Kind);
        Assert.Equal(-3.00m, negative.Total);
    }

    [Fact]
    public async Task Report_SiblingsOrderedByTotalDescending_TiesById()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for order");
        var a = await _data.CreateCategoryAsync(groupId, "A");
        var b = await _data.CreateCategoryAsync(groupId, "B");
        var c = await _data.CreateCategoryAsync(groupId, "C");
        var d = await _data.CreateCategoryAsync(groupId, "D");
        var b1 = await _data.CreateCategoryAsync(groupId, "B1", b.Id);
        var b2 = await _data.CreateCategoryAsync(groupId, "B2", b.Id);
        var b3 = await _data.CreateCategoryAsync(groupId, "B3", b.Id);
        await SpendAsync(groupId, userId, a.Id, 5.00m);
        await SpendAsync(groupId, userId, c.Id, 5.00m);
        await SpendAsync(groupId, userId, b1.Id, 1.00m);
        await SpendAsync(groupId, userId, b3.Id, 9.00m);

        var report = await ReportForDayAsync(userId);

        // B 10, then A and C tied at 5 (by id), then D 0, then "No category".
        Assert.Equal(
            [b.Id, a.Id, c.Id, d.Id, null],
            report.Rows.Select(r => r.CategoryId));
        // Nested level: B3 9, B1 1, B2 0.
        Assert.Equal(
            [b3.Id, b1.Id, b2.Id],
            CategoryRow(report, b.Id).Children.Select(r => r.CategoryId!.Value));
    }

    // ---------- Shares ----------

    [Fact]
    public async Task Report_Shares_ExactNotRounded()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for exact shares");
        var a = await _data.CreateCategoryAsync(groupId, "A");
        var b = await _data.CreateCategoryAsync(groupId, "B");
        var b1 = await _data.CreateCategoryAsync(groupId, "B1", b.Id);
        var b2 = await _data.CreateCategoryAsync(groupId, "B2", b.Id);
        await SpendAsync(groupId, userId, a.Id, 1.00m);
        await SpendAsync(groupId, userId, b1.Id, 0.50m);
        await SpendAsync(groupId, userId, b2.Id, 1.50m);

        var report = await ReportForDayAsync(userId);

        Assert.Equal(3.00m, report.Total);

        var aRow = CategoryRow(report, a.Id);
        Assert.Equal(1.00m / 3.00m, aRow.ShareOfTotal);
        Assert.Equal(aRow.ShareOfTotal, aRow.ShareOfParent);

        var bRow = CategoryRow(report, b.Id);
        Assert.Equal(2.00m / 3.00m, bRow.ShareOfTotal);
        Assert.Equal(bRow.ShareOfTotal, bRow.ShareOfParent);

        var b1Row = CategoryRow(report, b1.Id);
        Assert.Equal(0.50m / 3.00m, b1Row.ShareOfTotal);
        Assert.Equal(0.25m, b1Row.ShareOfParent);
        Assert.Equal(0.75m, CategoryRow(report, b2.Id).ShareOfParent);

        var noCategory = report.Rows[^1];
        Assert.Equal(0m, noCategory.ShareOfTotal);
        Assert.Equal(0m, noCategory.ShareOfParent);
    }

    [Fact]
    public async Task Report_Shares_NullWhenTotalZeroOrNegative()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for null shares");
        var a = await _data.CreateCategoryAsync(groupId, "A");
        var a1 = await _data.CreateCategoryAsync(groupId, "A1", a.Id);
        await SpendAsync(groupId, userId, a1.Id, 2.00m);
        await SpendAsync(groupId, userId, null, -2.00m);

        var nextDay = Day.AddDays(1);
        await SpendAsync(groupId, userId, a1.Id, -1.00m, date: nextDay);

        var zero = await ReportForDayAsync(userId);
        var negative = await _service.GetCategoryReportAsync(userId, nextDay, nextDay);

        Assert.Equal(0m, zero.Total);
        Assert.Equal(-1.00m, negative.Total);
        foreach (var report in new[] { zero, negative })
        {
            Assert.All(AllRows(report.Rows), r => Assert.Null(r.ShareOfTotal));
            Assert.All(report.Rows, r => Assert.Null(r.ShareOfParent));
        }

        // A child's share of a parent with a positive total is still defined.
        Assert.Equal(1m, CategoryRow(zero, a1.Id).ShareOfParent);
    }

    [Fact]
    public async Task Report_ShareOfParent_NullWhenParentTotalZero()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for zero parent");
        var a = await _data.CreateCategoryAsync(groupId, "A");
        var a1 = await _data.CreateCategoryAsync(groupId, "A1", a.Id);
        var a2 = await _data.CreateCategoryAsync(groupId, "A2", a.Id);
        var b = await _data.CreateCategoryAsync(groupId, "B");
        await SpendAsync(groupId, userId, a1.Id, 2.00m);
        await SpendAsync(groupId, userId, a2.Id, -2.00m);
        await SpendAsync(groupId, userId, b.Id, 4.00m);

        var report = await ReportForDayAsync(userId);

        var aRow = CategoryRow(report, a.Id);
        Assert.Equal(0m, aRow.Total);
        Assert.Equal(0m, aRow.ShareOfParent);
        Assert.Null(CategoryRow(report, a1.Id).ShareOfParent);
        Assert.Null(CategoryRow(report, a2.Id).ShareOfParent);
        Assert.Equal(0.5m, CategoryRow(report, a1.Id).ShareOfTotal);
        Assert.Equal(-0.5m, CategoryRow(report, a2.Id).ShareOfTotal);
    }

    // ---------- Amounts and period ----------

    [Fact]
    public async Task Report_PriceTimesQuantity_FractionalAndNegative_SummedExactly()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for exact sums");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        await SpendAsync(groupId, userId, food.Id, 1.99m, 0.333m);   // 0.66267
        await SpendAsync(groupId, userId, food.Id, -0.50m, 2.5m);    // -1.25
        await SpendAsync(groupId, userId, food.Id, 3.10m, 1.125m);   // 3.4875

        var report = await ReportForDayAsync(userId);

        Assert.Equal(2.90017m, CategoryRow(report, food.Id).Total);
        Assert.Equal(2.90017m, report.Total);
        Assert.Equal(3, report.PurchaseCount);
    }

    [Fact]
    public async Task Report_PeriodBoundaries_Included_DayBeforeAndAfterExcluded()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for period boundaries");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var from = new DateOnly(2026, 3, 10);
        var to = new DateOnly(2026, 3, 20);
        await SpendAsync(groupId, userId, food.Id, 100.00m, date: from.AddDays(-1));
        await SpendAsync(groupId, userId, food.Id, 1.00m, date: from);
        await SpendAsync(groupId, userId, food.Id, 2.00m, date: new DateOnly(2026, 3, 15));
        await SpendAsync(groupId, userId, food.Id, 4.00m, date: to);
        await SpendAsync(groupId, userId, food.Id, 200.00m, date: to.AddDays(1));

        var report = await _service.GetCategoryReportAsync(userId, from, to);

        Assert.Equal(7.00m, report.Total);
        Assert.Equal(3, report.PurchaseCount);
    }

    [Fact]
    public async Task Report_OneDayPeriod_Works()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for one-day period");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        await SpendAsync(groupId, userId, food.Id, 1.00m, date: Day.AddDays(-1));
        await SpendAsync(groupId, userId, food.Id, 2.00m, date: Day);
        await SpendAsync(groupId, userId, food.Id, 4.00m, date: Day.AddDays(1));

        var report = await _service.GetCategoryReportAsync(userId, Day, Day);

        Assert.Equal(ReportStatus.Ok, report.Status);
        Assert.Equal(2.00m, report.Total);
        Assert.Equal(1, report.PurchaseCount);
    }

    [Fact]
    public async Task Report_FromAfterTo_InvalidPeriod()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for invalid period");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        await SpendAsync(groupId, userId, food.Id, 2.00m);

        var report = await _service.GetCategoryReportAsync(userId, Day, Day.AddDays(-1));

        Assert.Equal(ReportStatus.InvalidPeriod, report.Status);
        Assert.Equal(0m, report.Total);
        Assert.Equal(0, report.PurchaseCount);
        Assert.Empty(report.Rows);
    }

    // ---------- Isolation and current category ----------

    [Fact]
    public async Task Report_OtherGroupIgnored()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for own report");
        var (otherGroupId, otherUserId) = await CreateUserInNewGroupAsync("Other group for report");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var otherFood = await _data.CreateCategoryAsync(otherGroupId, "Food");
        await _data.CreateCategoryAsync(otherGroupId, "Other");
        await SpendAsync(groupId, userId, food.Id, 3.00m);
        await SpendAsync(otherGroupId, otherUserId, otherFood.Id, 50.00m);
        await SpendAsync(otherGroupId, otherUserId, null, 70.00m);

        var report = await ReportForDayAsync(userId);

        Assert.Equal(
            [food.Id],
            AllRows(report.Rows).Where(r => r.Kind == ReportRowKind.Category).Select(r => r.CategoryId!.Value));
        Assert.Equal(3.00m, report.Total);
        Assert.Equal(1, report.PurchaseCount);
        Assert.Equal(0m, report.Rows[^1].Total);
    }

    [Fact]
    public async Task Report_UsesProductsCurrentCategory()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for current category");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var pets = await _data.CreateCategoryAsync(groupId, "Pets");
        var product = await _data.CreateProductAsync(groupId, "cat food", food.Id);
        await AddPurchaseAsync(groupId, userId, product.Id, 6.00m);

        var status = await new ProductService(fixture.DbFactory).SetCategoryAsync(userId, product.Id, pets.Id);
        var report = await ReportForDayAsync(userId);

        Assert.Equal(ProductStatus.Ok, status);
        Assert.Equal(0m, CategoryRow(report, food.Id).Total);
        Assert.Equal(6.00m, CategoryRow(report, pets.Id).Total);
        Assert.Equal(1, CategoryRow(report, pets.Id).PurchaseCount);
    }

    // ---------- Queries ----------

    // A factory on the same database whose contexts record every executed SQL command.
    private sealed class LoggingDbFactory(string connectionString, List<string> commands)
        : IDbContextFactory<FamilyBudgetDbContext>
    {
        private readonly DbContextOptions<FamilyBudgetDbContext> _options =
            new DbContextOptionsBuilder<FamilyBudgetDbContext>()
                .UseNpgsql(connectionString)
                .LogTo(commands.Add, [RelationalEventId.CommandExecuted])
                .Options;

        public FamilyBudgetDbContext CreateDbContext() => new(_options);
    }

    [Fact]
    public async Task Report_AggregationRunsInDatabase_FixedNumberOfQueries()
    {
        var (groupId, userId) = await CreateUserInNewGroupAsync("Group for query count");
        var food = await _data.CreateCategoryAsync(groupId, "Food");
        var dairy = await _data.CreateCategoryAsync(groupId, "Dairy", food.Id);
        var pets = await _data.CreateCategoryAsync(groupId, "Pets");
        foreach (var categoryId in new int?[] { food.Id, dairy.Id, dairy.Id, pets.Id, null, null })
        {
            await SpendAsync(groupId, userId, categoryId, 1.25m, 2m);
        }

        var commands = new List<string>();
        var service = new ReportService(new LoggingDbFactory(fixture.ConnectionString, commands));

        var report = await service.GetCategoryReportAsync(userId, Day, Day);

        Assert.Equal(15.00m, report.Total);
        // The group, the categories, the aggregation: independent of the number of
        // categories and purchases.
        Assert.Equal(3, commands.Count);
        var aggregation = Assert.Single(commands, c => c.Contains("GROUP BY"));
        Assert.Contains("sum(", aggregation);
        Assert.Contains("count(*)", aggregation);

        TestContext.Current.TestOutputHelper?.WriteLine(aggregation);
    }
}
