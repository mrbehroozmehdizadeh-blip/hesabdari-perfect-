namespace Samaneh.Domain;

/// <summary>Deterministic base-pay calculation using exact decimal arithmetic.</summary>
public readonly record struct PayrollBasePayResult(decimal Amount, decimal PaidQuantity);

public static class PayrollBasePayCalculator
{
    public static PayrollBasePayResult Calculate(
        string salaryBasis,
        decimal salaryRate,
        decimal workDaysPerMonth,
        decimal workHoursPerMonth,
        decimal workedDays,
        decimal paidLeaveDays,
        decimal workedHours)
    {
        if (salaryRate < 0 || workDaysPerMonth <= 0 || workHoursPerMonth <= 0 ||
            workedDays < 0 || paidLeaveDays < 0 || workedHours < 0)
            throw new ArgumentOutOfRangeException(nameof(salaryRate), "Payroll inputs must be non-negative and contractual denominators must be positive.");

        var paidDays = workedDays + paidLeaveDays;
        var paidHours = workedHours + paidLeaveDays * workHoursPerMonth / workDaysPerMonth;

        var (amount, quantity) = salaryBasis switch
        {
            "MONTHLY" => (salaryRate * paidDays / workDaysPerMonth, paidDays),
            "DAILY" => (salaryRate * paidDays, paidDays),
            "HOURLY" => (salaryRate * paidHours, paidHours),
            _ => throw new ArgumentException("Unsupported salary basis.", nameof(salaryBasis))
        };

        return new(
            decimal.Round(amount, 8, MidpointRounding.AwayFromZero),
            decimal.Round(quantity, 8, MidpointRounding.AwayFromZero));
    }
}
