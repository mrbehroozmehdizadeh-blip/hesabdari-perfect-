using Samaneh.Domain;

namespace Samaneh.Domain.Tests;

public sealed class PayrollBasePayCalculatorTests
{
    [Fact]
    public void MonthlySalary_IncludesWorkedAndPaidLeaveDays()
    {
        var result = PayrollBasePayCalculator.Calculate("MONTHLY", 26000000m, 26m, 220m, 20m, 2m, 170m);
        Assert.Equal(22000000m, result.Amount);
        Assert.Equal(22m, result.PaidQuantity);
    }

    [Fact]
    public void DailySalary_IncludesPaidLeaveDays()
    {
        var result = PayrollBasePayCalculator.Calculate("DAILY", 1000000m, 26m, 220m, 20m, 2m, 170m);
        Assert.Equal(22000000m, result.Amount);
        Assert.Equal(22m, result.PaidQuantity);
    }

    [Fact]
    public void HourlySalary_IncludesEquivalentHoursForPaidLeave()
    {
        var result = PayrollBasePayCalculator.Calculate("HOURLY", 100000m, 26m, 220m, 20m, 2m, 170m);
        Assert.Equal(18692307.69230769m, result.Amount);
        Assert.Equal(186.92307692m, result.PaidQuantity);
    }

    [Fact]
    public void UnsupportedSalaryBasisIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            PayrollBasePayCalculator.Calculate("WEEKLY", 100m, 26m, 220m, 20m, 0m, 170m));
    }

    [Fact]
    public void ZeroContractualDenominatorIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PayrollBasePayCalculator.Calculate("HOURLY", 100m, 0m, 220m, 20m, 0m, 170m));
    }
}


public sealed class PayrollTaxBracketCalculatorTests
{
    [Theory]
    [InlineData(0, 0, 100, true)]
    [InlineData(99.99, 0, 100, true)]
    [InlineData(100, 0, 100, false)]
    [InlineData(100, 100, 200, true)]
    [InlineData(199.99, 100, 200, true)]
    [InlineData(200, 100, 200, false)]
    public void UsesHalfOpenTaxBracketRanges(decimal amount, decimal lower, decimal upper, bool expected)
    {
        Assert.Equal(expected, PayrollTaxBracketCalculator.Contains(amount, lower, upper));
    }

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(1000000, 100, true)]
    [InlineData(99.99, 100, false)]
    public void SupportsUnboundedFinalBracket(decimal amount, decimal lower, bool expected)
    {
        Assert.Equal(expected, PayrollTaxBracketCalculator.Contains(amount, lower, null));
    }
}
