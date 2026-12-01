using System.Globalization;

namespace FamilyBudget.Services;

// A date range shown in the purchase list, both ends included.
public readonly record struct Period(DateOnly From, DateOnly To);

// Reads and writes the period in the query string ("from" and "to", format yyyy-MM-dd),
// independently of the current culture. Knows nothing about "today": when there is no
// valid period, the caller decides what to show.
public static class PeriodQuery
{
    private const string DateFormat = "yyyy-MM-dd";

    // Returns null ("no period") when a value is missing, malformed or not a real date,
    // or when From is later than To.
    public static Period? Parse(string? from, string? to)
    {
        if (!TryParseDate(from, out var fromDate) || !TryParseDate(to, out var toDate) || fromDate > toDate)
        {
            return null;
        }

        return new Period(fromDate, toDate);
    }

    // The query string part without the leading '?', e.g. "from=2026-10-01&to=2026-10-31".
    public static string ToQuery(Period period) =>
        $"from={FormatDate(period.From)}&to={FormatDate(period.To)}";

    public static string FormatDate(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static bool TryParseDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
