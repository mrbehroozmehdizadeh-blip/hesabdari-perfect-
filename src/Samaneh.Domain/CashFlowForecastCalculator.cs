namespace Samaneh.Domain;

public enum CashFlowDirection
{
    Inflow,
    Outflow
}

public sealed record CashFlowForecastInput(
    string CurrencyCode,
    string Bucket,
    CashFlowDirection Direction,
    int Count,
    decimal Amount);

public sealed record CashFlowForecastBucket(
    string CurrencyCode,
    string Bucket,
    int InflowCount,
    decimal InflowAmount,
    int OutflowCount,
    decimal OutflowAmount,
    decimal NetAmount);

public static class CashFlowForecastCalculator
{
    private static readonly IReadOnlyDictionary<string, int> BucketOrder =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["OVERDUE"] = 0,
            ["DUE_1_7"] = 1,
            ["DUE_8_30"] = 2,
            ["DUE_31_90"] = 3,
            ["DUE_91_PLUS"] = 4
        };

    public static IReadOnlyList<CashFlowForecastBucket> Calculate(
        IEnumerable<CashFlowForecastInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var normalized = inputs.Select(input =>
        {
            ArgumentNullException.ThrowIfNull(input);
            var currency = input.CurrencyCode?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3 ||
                currency.Any(character => !char.IsAsciiLetterUpper(character)))
                throw new ArgumentException("Currency must be a three-letter uppercase code.", nameof(inputs));

            if (string.IsNullOrWhiteSpace(input.Bucket) || !BucketOrder.ContainsKey(input.Bucket))
                throw new ArgumentException($"Unsupported cash-flow bucket '{input.Bucket}'.", nameof(inputs));

            if (!Enum.IsDefined(input.Direction))
                throw new ArgumentOutOfRangeException(nameof(inputs), "Cash-flow direction is invalid.");

            if (input.Count <= 0 || input.Amount <= 0m)
                throw new ArgumentOutOfRangeException(nameof(inputs), "Cash-flow count and amount must be positive.");

            return input with { CurrencyCode = currency };
        }).ToArray();

        return normalized
            .GroupBy(input => (input.CurrencyCode, input.Bucket))
            .Select(group =>
            {
                var inflows = group.Where(input => input.Direction == CashFlowDirection.Inflow).ToArray();
                var outflows = group.Where(input => input.Direction == CashFlowDirection.Outflow).ToArray();
                var inflowAmount = inflows.Sum(input => input.Amount);
                var outflowAmount = outflows.Sum(input => input.Amount);

                return new CashFlowForecastBucket(
                    group.Key.CurrencyCode,
                    group.Key.Bucket,
                    inflows.Sum(input => input.Count),
                    inflowAmount,
                    outflows.Sum(input => input.Count),
                    outflowAmount,
                    inflowAmount - outflowAmount);
            })
            .OrderBy(item => item.CurrencyCode, StringComparer.Ordinal)
            .ThenBy(item => BucketOrder[item.Bucket])
            .ToArray();
    }
}
