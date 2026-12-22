using Xunit;

namespace Samaneh.Api.IntegrationTests;

public sealed class BankStatementBalanceValidatorTests
{
    [Fact]
    public void AcceptsStatementWhenEveryRunningBalanceReconciles()
    {
        var rows = new[]
        {
            new BankStatementRow(2, new DateOnly(2026, 12, 2), "B-2", "واریز", 250m, 1_250m),
            new BankStatementRow(1, new DateOnly(2026, 12, 1), "B-1", "برداشت", -100m, 1_000m)
        };

        Assert.True(BankStatementBalanceValidator.IsConsistent(1_100m, 1_250m, rows, out var invalidLine));
        Assert.Equal(0, invalidLine);
    }

    [Fact]
    public void RejectsStatementWhenAnIntermediateRunningBalanceIsWrongEvenIfClosingBalanceMatches()
    {
        var rows = new[]
        {
            new BankStatementRow(1, new DateOnly(2026, 12, 1), "B-1", "واریز", 100m, 1_250m),
            new BankStatementRow(2, new DateOnly(2026, 12, 2), "B-2", "برداشت", -50m, 1_150m)
        };

        Assert.False(BankStatementBalanceValidator.IsConsistent(1_100m, 1_150m, rows, out var invalidLine));
        Assert.Equal(1, invalidLine);
    }

    [Fact]
    public void AcceptsSparseRunningBalancesWhenReportedValuesMatchCumulativeMovements()
    {
        var rows = new[]
        {
            new BankStatementRow(1, new DateOnly(2026, 12, 1), "B-1", "واریز", 100m, null),
            new BankStatementRow(2, new DateOnly(2026, 12, 2), "B-2", "برداشت", -25m, 1_075m)
        };

        Assert.True(BankStatementBalanceValidator.IsConsistent(1_000m, 1_075m, rows, out _));
    }

    [Fact]
    public void RejectsClosingBalanceThatDoesNotEqualOpeningPlusMovements()
    {
        var rows = new[]
        {
            new BankStatementRow(1, new DateOnly(2026, 12, 1), "B-1", "واریز", 100m, null)
        };

        Assert.False(BankStatementBalanceValidator.IsConsistent(1_000m, 1_101m, rows, out _));
    }
}
