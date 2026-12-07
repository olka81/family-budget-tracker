namespace FamilyBudget.Services;

// InvalidPeriod: From is later than To; nothing was computed.
public enum ReportStatus { Ok, InvalidPeriod }

// Category: a category of the group (its total includes all its subcategories).
// Direct: the spending booked directly on a category that also has subcategories.
// NoCategory: the spending of products without a category.
public enum ReportRowKind { Category, Direct, NoCategory }

// Rows are the top-level rows; empty unless Ok. Total = sum of all purchases of the period.
public record CategoryReport(ReportStatus Status, decimal Total, int PurchaseCount, IReadOnlyList<ReportRow> Rows);

// CategoryId: the category for Category and Direct rows, null for NoCategory.
// Name: the category name for Category rows, "" for Direct and NoCategory (the page labels them).
// Shares are exact fractions (0.25 = 25 %), never rounded; null when the denominator is <= 0.
// ShareOfParent of a top-level row is relative to the report total.
public record ReportRow(
    ReportRowKind Kind,
    int? CategoryId,
    string Name,
    decimal Total,
    int PurchaseCount,
    decimal? ShareOfTotal,
    decimal? ShareOfParent,
    IReadOnlyList<ReportRow> Children);
