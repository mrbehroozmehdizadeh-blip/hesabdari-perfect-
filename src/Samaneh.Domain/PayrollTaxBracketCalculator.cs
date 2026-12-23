namespace Samaneh.Domain;

/// <summary>
/// Evaluates tax brackets using the same half-open interval convention
/// enforced by the database overlap invariant: [lower, upper).
/// </summary>
public static class PayrollTaxBracketCalculator
{
    public static bool Contains(decimal taxableBase, decimal lowerBound, decimal? upperBound)
    {
        if (upperBound.HasValue && upperBound.Value <= lowerBound)
            throw new ArgumentOutOfRangeException(nameof(upperBound), "Tax bracket upper bound must exceed its lower bound.");

        return taxableBase >= lowerBound && (!upperBound.HasValue || taxableBase < upperBound.Value);
    }
}
