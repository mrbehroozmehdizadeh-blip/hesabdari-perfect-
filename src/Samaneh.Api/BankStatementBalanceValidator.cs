using System.Linq;

public static class BankStatementBalanceValidator
{
    public static bool IsConsistent(
        decimal openingBalance,
        decimal closingBalance,
        IReadOnlyList<BankStatementRow> rows,
        out int invalidLineNumber)
    {
        invalidLineNumber = 0;
        var calculatedBalance = openingBalance;
        try
        {
            foreach (var row in rows.OrderBy(x => x.LineNumber))
            {
                calculatedBalance = checked(calculatedBalance + row.Amount);
                if (row.RunningBalance is decimal reportedBalance && reportedBalance != calculatedBalance)
                {
                    invalidLineNumber = row.LineNumber;
                    return false;
                }
            }
        }
        catch (OverflowException)
        {
            return false;
        }

        return calculatedBalance == closingBalance;
    }
}
