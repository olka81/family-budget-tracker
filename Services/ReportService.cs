using FamilyBudget.Data;
using Microsoft.EntityFrameworkCore;

namespace FamilyBudget.Services;

public class ReportService(IDbContextFactory<FamilyBudgetDbContext> dbFactory)
{
    // Factory, not DbContext itself: each method creates a short-lived context (Architecture Decision #7)
    private readonly IDbContextFactory<FamilyBudgetDbContext> _dbFactory = dbFactory;

    // Spending by category for the period (both ends included): the whole category tree of the
    // group with rolled-up totals, plus a "No category" row. The purchases are aggregated in the
    // database in one query; the tree, the roll-up and the shares are built in memory.
    // A purchase belongs to the CURRENT category of its product.
    public async Task<CategoryReport> GetCategoryReportAsync(int userId, DateOnly from, DateOnly to)
    {
        if (from > to)
        {
            return new CategoryReport(ReportStatus.InvalidPeriod, 0m, 0, []);
        }

        await using var db = await _dbFactory.CreateDbContextAsync();

        var groupId = await GetGroupIdAsync(db, userId);

        var categories = await db.Categories
            .Where(c => c.FamilyGroupId == groupId)
            .Select(c => new CategoryItem(c.Id, c.Name, c.ParentCategoryId))
            .ToListAsync();

        // One grouped query; the key is null for products without a category.
        var spending = await db.Purchases
            .Where(p => p.FamilyGroupId == groupId && p.Date >= from && p.Date <= to)
            .GroupBy(p => p.Product.CategoryId)
            .Select(g => new
            {
                CategoryId = g.Key,
                Total = g.Sum(p => p.Price * p.Quantity),
                Count = g.Count()
            })
            .ToListAsync();

        var direct = spending
            .Where(s => s.CategoryId is not null)
            .ToDictionary(s => s.CategoryId!.Value, s => new Amount(s.Total, s.Count));
        var noCategory = spending
            .Where(s => s.CategoryId is null)
            .Select(s => new Amount(s.Total, s.Count))
            .SingleOrDefault() ?? Amount.Zero;

        var reportTotal = spending.Sum(s => s.Total);
        var reportCount = spending.Sum(s => s.Count);

        var childrenByParent = categories.ToLookup(c => c.ParentCategoryId);

        // Pass 1: totals, counts and order.
        Node Build(CategoryItem category)
        {
            var children = Order(childrenByParent[category.Id].Select(Build));
            var own = direct.GetValueOrDefault(category.Id, Amount.Zero);

            var total = own.Total + children.Sum(c => c.Total);
            var count = own.Count + children.Sum(c => c.Count);

            // Only a category with subcategories gets a separate row for its direct spending;
            // for a leaf the category row itself is the direct spending.
            if (children.Count > 0 && own.Count > 0)
            {
                children.Add(new Node(ReportRowKind.Direct, category.Id, "", own.Total, own.Count, []));
            }

            return new Node(ReportRowKind.Category, category.Id, category.Name, total, count, children);
        }

        var top = Order(childrenByParent[null].Select(Build));
        top.Add(new Node(ReportRowKind.NoCategory, null, "", noCategory.Total, noCategory.Count, []));

        // Pass 2: shares. The "parent" of a top-level row is the report total.
        ReportRow ToRow(Node node, decimal parentTotal) => new(
            node.Kind,
            node.CategoryId,
            node.Name,
            node.Total,
            node.Count,
            Share(node.Total, reportTotal),
            Share(node.Total, parentTotal),
            node.Children.Select(c => ToRow(c, node.Total)).ToList());

        return new CategoryReport(
            ReportStatus.Ok, reportTotal, reportCount, top.Select(n => ToRow(n, reportTotal)).ToList());
    }

    // Exact decimal division; undefined (null) when the denominator is zero or negative.
    private static decimal? Share(decimal value, decimal denominator) =>
        denominator > 0 ? value / denominator : null;

    // Within a level: largest total first, ties by category id.
    private static List<Node> Order(IEnumerable<Node> nodes) =>
        nodes.OrderByDescending(n => n.Total).ThenBy(n => n.CategoryId).ToList();

    private static Task<int> GetGroupIdAsync(FamilyBudgetDbContext db, int userId) =>
        db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.FamilyGroupId)
            .SingleAsync();

    private sealed record CategoryItem(int Id, string Name, int? ParentCategoryId);

    private sealed record Amount(decimal Total, int Count)
    {
        public static readonly Amount Zero = new(0m, 0);
    }

    private sealed record Node(
        ReportRowKind Kind, int? CategoryId, string Name, decimal Total, int Count, List<Node> Children);
}
