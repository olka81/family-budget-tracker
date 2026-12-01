using System.Globalization;
using FamilyBudget.Services;

namespace FamilyBudget.Tests;

// Plain unit tests: no database needed.
public class PeriodQueryTests
{
    [Theory]
    [InlineData("2026-10-01", "2026-10-31")]
    [InlineData("2026-10-15", "2026-10-15")]
    [InlineData("2025-12-01", "2026-01-31")]
    public void Parse_ValidPeriod_ReturnsIt(string from, string to)
    {
        var period = PeriodQuery.Parse(from, to);

        Assert.Equal(new Period(DateOnly.Parse(from, CultureInfo.InvariantCulture),
            DateOnly.Parse(to, CultureInfo.InvariantCulture)), period);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("2026-10-01", null)]
    [InlineData(null, "2026-10-31")]
    [InlineData("", "")]
    [InlineData("2026-10-01", "")]
    [InlineData("abc", "2026-10-31")]
    [InlineData("2026-10-01", "abc")]
    [InlineData("01.10.2026", "31.10.2026")]
    [InlineData("2026-10-1", "2026-10-31")]
    [InlineData("2026-02-01", "2026-02-30")]
    [InlineData("2026-10-31", "2026-10-01")]
    public void Parse_NoPeriod_ReturnsNull(string? from, string? to)
    {
        Assert.Null(PeriodQuery.Parse(from, to));
    }

    [Theory]
    [InlineData("ru-RU")]
    [InlineData("en-US")]
    public void Parse_DoesNotDependOnCulture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            Assert.Equal(
                new Period(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)),
                PeriodQuery.Parse("2026-10-01", "2026-10-31"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("ru-RU")]
    [InlineData("en-US")]
    public void ToQuery_UsesInvariantFormat(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            var query = PeriodQuery.ToQuery(new Period(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)));

            Assert.Equal("from=2026-10-01&to=2026-10-31", query);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ToQuery_ThenParse_RoundTrips()
    {
        var period = new Period(new DateOnly(2026, 2, 3), new DateOnly(2026, 11, 28));

        var parameters = PeriodQuery.ToQuery(period)
            .Split('&')
            .Select(part => part.Split('='))
            .ToDictionary(pair => pair[0], pair => pair[1]);

        Assert.Equal(period, PeriodQuery.Parse(parameters["from"], parameters["to"]));
    }
}
