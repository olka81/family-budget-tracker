namespace FamilyBudget.Services;

// One row of the report table as shown: the report row, its depth (0 = top level),
// whether it has a ▸/▾ toggle (it has visible children) and whether it is expanded.
public record VisibleRow(ReportRow Row, int Depth, bool HasToggle, bool IsExpanded);

// Plain logic of the report page: quick periods, labels and the visible rows of the tree.
public static class ReportPageHelpers
{
    public static Period ThisMonth(DateOnly today) =>
        new(FirstDayOfMonth(today), LastDayOfMonth(today));

    public static Period LastMonth(DateOnly today)
    {
        var dayInLastMonth = FirstDayOfMonth(today).AddDays(-1);
        return new Period(FirstDayOfMonth(dayInLastMonth), dayInLastMonth);
    }

    public static Period ThisYear(DateOnly today) =>
        new(new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31));

    public static string Label(ReportRow row) => row.Kind switch
    {
        ReportRowKind.Direct => "(directly)",
        ReportRowKind.NoCategory => "No category",
        _ => row.Name
    };

    // The rows to show, in the service's order. A row's children are listed only when the
    // row is expanded (by category id). With hideEmpty, a row without purchases is skipped
    // together with its subtree (counts roll up, so the subtree has no purchases either).
    public static IReadOnlyList<VisibleRow> VisibleRows(
        IReadOnlyList<ReportRow> rows, IReadOnlySet<int> expandedIds, bool hideEmpty)
    {
        var result = new List<VisibleRow>();
        Add(rows, 0);
        return result;

        bool IsShown(ReportRow row) => !hideEmpty || row.PurchaseCount > 0;

        void Add(IReadOnlyList<ReportRow> level, int depth)
        {
            foreach (var row in level.Where(IsShown))
            {
                var hasToggle = row.Children.Any(IsShown);
                var isExpanded = hasToggle && IsExpandable(row) && expandedIds.Contains(row.CategoryId!.Value);

                result.Add(new VisibleRow(row, depth, hasToggle, isExpanded));
                if (isExpanded)
                {
                    Add(row.Children, depth + 1);
                }
            }
        }
    }

    // Ids of every category row that has children, for "Expand all".
    public static IReadOnlySet<int> ExpandableIds(IReadOnlyList<ReportRow> rows)
    {
        var result = new HashSet<int>();
        Collect(rows);
        return result;

        void Collect(IReadOnlyList<ReportRow> level)
        {
            foreach (var row in level.Where(r => IsExpandable(r) && r.Children.Count > 0))
            {
                result.Add(row.CategoryId!.Value);
                Collect(row.Children);
            }
        }
    }

    // Only category rows have children; a Direct row carries its parent's id but never has any.
    private static bool IsExpandable(ReportRow row) => row.Kind == ReportRowKind.Category;

    private static DateOnly FirstDayOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    private static DateOnly LastDayOfMonth(DateOnly date) =>
        new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));
}
