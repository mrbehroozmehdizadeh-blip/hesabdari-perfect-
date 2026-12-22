using Samaneh.Domain;

namespace Samaneh.Domain.Tests;

public sealed class CashFlowForecastCalculatorTests
{
    [Fact]
    public void Calculate_NetsInvoiceAndInstrumentFlowsExactlyOnce()
    {
        var result = CashFlowForecastCalculator.Calculate([
            new("IRR", "DUE_1_7", CashFlowDirection.Inflow, 2, 1_000.25m),
            new("IRR", "DUE_1_7", CashFlowDirection.Inflow, 1, 250.75m),
            new("IRR", "DUE_1_7", CashFlowDirection.Outflow, 1, 400m)
        ]);

        var bucket = Assert.Single(result);
        Assert.Equal("IRR", bucket.CurrencyCode);
        Assert.Equal("DUE_1_7", bucket.Bucket);
        Assert.Equal(3, bucket.InflowCount);
        Assert.Equal(1_251m, bucket.InflowAmount);
        Assert.Equal(1, bucket.OutflowCount);
        Assert.Equal(400m, bucket.OutflowAmount);
        Assert.Equal(851m, bucket.NetAmount);
    }

    [Fact]
    public void Calculate_DoesNotNetAcrossCurrenciesOrDueBuckets()
    {
        var result = CashFlowForecastCalculator.Calculate([
            new("IRR", "OVERDUE", CashFlowDirection.Inflow, 1, 100m),
            new("USD", "OVERDUE", CashFlowDirection.Outflow, 1, 100m),
            new("IRR", "DUE_8_30", CashFlowDirection.Outflow, 1, 25m)
        ]);

        Assert.Equal(3, result.Count);
        Assert.Equal(100m, result.Single(x => x.CurrencyCode == "IRR" && x.Bucket == "OVERDUE").NetAmount);
        Assert.Equal(-100m, result.Single(x => x.CurrencyCode == "USD").NetAmount);
        Assert.Equal(-25m, result.Single(x => x.CurrencyCode == "IRR" && x.Bucket == "DUE_8_30").NetAmount);
    }

    [Theory]
    [InlineData("", "DUE_1_7", 1, 1)]
    [InlineData("IRR", "UNKNOWN", 1, 1)]
    [InlineData("IRR", "DUE_1_7", 0, 1)]
    [InlineData("IRR", "DUE_1_7", 1, 0)]
    public void Calculate_RejectsInvalidInput(string currency, string bucket, int count, decimal amount)
    {
        Assert.ThrowsAny<ArgumentException>(() => CashFlowForecastCalculator.Calculate([
            new(currency, bucket, CashFlowDirection.Inflow, count, amount)
        ]));
    }

    [Fact]
    public void Calculate_RejectsNegativeAmounts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CashFlowForecastCalculator.Calculate([
            new("IRR", "OVERDUE", CashFlowDirection.Inflow, 1, -1m)
        ]));
    }

    [Fact]
    public void Calculate_EmptyInputReturnsNoBuckets()
    {
        Assert.Empty(CashFlowForecastCalculator.Calculate([]));
    }
}
