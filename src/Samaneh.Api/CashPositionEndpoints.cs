using System.Globalization;
using System.Security.Claims;
using Npgsql;

public static class CashPositionEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/cash-position").RequireAuthorization();
        group.MapGet("/", async Task<IResult> (Guid companyId, DateOnly? asOf, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tenant) ||
                !Guid.TryParse(user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var actor) || ds is null)
                return Results.Unauthorized();
            var date = asOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await using (var tenantCmd = new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)", c, tx))
            {
                tenantCmd.Parameters.AddWithValue("tenant", tenant.ToString());
                await tenantCmd.ExecuteNonQueryAsync(ct);
            }
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "BANK_READ", ct))
                return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                WITH latest AS (
                    SELECT DISTINCT ON (s.bank_account_id)
                           s.bank_account_id,s.statement_date,s.statement_reference,s.closing_balance,s.imported_at
                      FROM bank_statements s
                     WHERE s.tenant_id=@t AND s.company_id=@c AND s.statement_date<=@asof
                     ORDER BY s.bank_account_id,s.statement_date DESC,s.imported_at DESC,s.id DESC
                )
                SELECT b.id,b.bank_name,b.account_title,b.account_number_masked,b.currency_code,
                       b.ledger_account_id,a.account_code,a.account_name,b.is_active,
                       l.statement_date,l.statement_reference,l.closing_balance
                  FROM bank_accounts b
                  JOIN accounts a ON a.tenant_id=b.tenant_id AND a.company_id=b.company_id AND a.id=b.ledger_account_id
                  LEFT JOIN latest l ON l.bank_account_id=b.id
                 WHERE b.tenant_id=@t AND b.company_id=@c AND b.is_active=true
                 ORDER BY b.currency_code,b.bank_name,b.account_title
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant);
            cmd.Parameters.AddWithValue("c", companyId);
            cmd.Parameters.AddWithValue("asof", date);
            var accounts = new List<object>();
            var totals = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var missing = 0;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct))
                {
                    var currency = r.GetString(4).Trim();
                    var hasBalance = !r.IsDBNull(9);
                    decimal? balance = hasBalance ? r.GetDecimal(11) : null;
                    if (balance.HasValue) totals[currency] = totals.GetValueOrDefault(currency) + balance.Value;
                    else missing++;
                    accounts.Add(new {
                        bankAccountId = r.GetGuid(0), bankName = r.GetString(1), accountTitle = r.GetString(2),
                        accountNumberMasked = r.GetString(3), currencyCode = currency,
                        ledgerAccountId = r.GetGuid(5), ledgerAccountCode = r.GetString(6), ledgerAccountName = r.GetString(7),
                        statementDate = hasBalance ? r.GetFieldValue<DateOnly>(9) : (DateOnly?)null,
                        statementReference = hasBalance ? r.GetString(10) : null,
                        closingBalance = balance?.ToString("0.################", CultureInfo.InvariantCulture),
                        status = hasBalance ? "AVAILABLE" : "NO_STATEMENT"
                    });
                }
            }
            await tx.CommitAsync(ct);
            return Results.Ok(new {
                asOf = date,
                source = "LATEST_IMPORTED_BANK_STATEMENT",
                currencyTotals = totals.OrderBy(x => x.Key).Select(x => new {
                    currencyCode = x.Key,
                    balance = x.Value.ToString("0.################", CultureInfo.InvariantCulture)
                }),
                accountCount = accounts.Count,
                accountsWithoutStatement = missing,
                accounts
            });
        });
    }
}
