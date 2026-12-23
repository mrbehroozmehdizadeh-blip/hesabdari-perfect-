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
    [Fact]
    public void UsesHalfOpenTaxBracketRanges()
    {
        Assert.True(PayrollTaxBracketCalculator.Contains(0m, 0m, 100m));
        Assert.True(PayrollTaxBracketCalculator.Contains(99.99m, 0m, 100m));
        Assert.False(PayrollTaxBracketCalculator.Contains(100m, 0m, 100m));
        Assert.True(PayrollTaxBracketCalculator.Contains(100m, 100m, 200m));
        Assert.True(PayrollTaxBracketCalculator.Contains(199.99m, 100m, 200m));
        Assert.False(PayrollTaxBracketCalculator.Contains(200m, 100m, 200m));
    }

    [Fact]
    public void SupportsUnboundedFinalBracket()
    {
        Assert.False(PayrollTaxBracketCalculator.Contains(99.99m, 100m, null));
        Assert.True(PayrollTaxBracketCalculator.Contains(100m, 100m, null));
        Assert.True(PayrollTaxBracketCalculator.Contains(1000000m, 100m, null));
    }

    [Fact]
    public void RejectsEmptyOrReversedBracket()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PayrollTaxBracketCalculator.Contains(100m, 100m, 100m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PayrollTaxBracketCalculator.Contains(100m, 200m, 100m));
    }
}
