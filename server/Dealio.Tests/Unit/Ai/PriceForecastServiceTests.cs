namespace Dealio.Tests.Unit.Ai;

using Dealio.Infrastructure.Ai;

public class PriceForecastServiceTests
{
    private static ForecastObservation Point(int day, decimal price, string currency = "EGP")
        => new(new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc), price, currency);

    [Fact]
    public void SelectBestSeries_PrefersTheSeriesWithMostObservations()
    {
        var sparse = new List<ForecastObservation> { Point(1, 100), Point(2, 99) };
        var dense = Enumerable.Range(1, 20).Select(day => Point(day, 100 - day)).ToList();

        var best = PriceForecastService.SelectBestSeries([sparse, dense]);

        Assert.Equal(20, best.Count);
    }

    [Fact]
    public void SelectBestSeries_BreaksTiesWithTheFreshestPoint()
    {
        var older = new List<ForecastObservation> { Point(1, 100), Point(2, 99) };
        var newer = new List<ForecastObservation> { Point(5, 100), Point(6, 98) };

        var best = PriceForecastService.SelectBestSeries([older, newer]);

        Assert.Equal(6, best[^1].RecordedAt.Day);
    }

    [Fact]
    public void SelectBestSeries_SortsAndCollapsesDuplicateTimestamps()
    {
        var messy = new List<ForecastObservation>
        {
            Point(3, 90),
            Point(1, 100),
            Point(3, 91),
            Point(2, 95),
        };

        var best = PriceForecastService.SelectBestSeries([messy]);

        Assert.Equal([1, 2, 3], best.Select(point => point.RecordedAt.Day));
        Assert.Equal(91m, best[^1].Price);
    }

    [Fact]
    public void SelectBestSeries_ReturnsEmptyWhenNothingWasScraped()
    {
        Assert.Empty(PriceForecastService.SelectBestSeries([[], []]));
    }
}
