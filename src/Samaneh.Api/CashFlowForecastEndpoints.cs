using System.Globalization;
using System.Security.Claims;
using Npgsql;
using Samaneh.Domain;

public static class CashFlowForecastEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/companies/{companyId:guid}/cash-flow-forecast", async Task<IResult>
            (Guid companyId, DateOnly? asOf, int? horizonDays, ClaimsPrincipal user,
             NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tenant) ||
                !Guid.TryParse(user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var actor) ||
                ds is null)
                return Results.Unauthorized();

            var start = asOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var days = horizonDays ?? 90;
            if (start > DateOnly.FromDateTime(DateTime.UtcNow))
                return Results.BadRequest(new { error = "تاریخ مبنا نمی‌تواند در آینده باشد." });
            if (days is < 1 or > 365)
                return Results.BadRequest(new { error = "افق پیش‌بینی باید بین ۱ تا ۳۶۵ روز باشد." });

            var end = start.AddDays(days);
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await using (var tenantCmd = new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)", c, tx))
            {
                tenantCmd.Parameters.AddWithValue("tenant", tenant.ToString());
                await tenantCmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var permission in new[] { "BANK_READ", "INVOICES_READ", "TREASURY_READ" })
                if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, permission, ct))
                    return Results.Forbid();

            var bank = new List<object>();
            var bankTotals = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var bankAccountCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var missingStatements = new Dictionary<string, int>(StringComparer.Ordinal);
            var statementsNotOnAsOf = new Dictionary<string, int>(StringComparer.Ordinal);

            await using (var cmd = new NpgsqlCommand("""
                WITH latest AS (
                    SELECT DISTINCT ON(s.bank_account_id)
                           s.bank_account_id,s.statement_date,s.statement_reference,s.closing_balance
                      FROM bank_statements s
                     WHERE s.tenant_id=@t AND s.company_id=@c AND s.statement_date<=@asof
                     ORDER BY s.bank_account_id,s.statement_date DESC,s.imported_at DESC,s.id DESC
                )
                SELECT b.id,b.bank_name,b.account_title,b.currency_code,
                       l.statement_date,l.statement_reference,l.closing_balance
                  FROM bank_accounts b
                  LEFT JOIN latest l ON l.bank_account_id=b.id
                 WHERE b.tenant_id=@t AND b.company_id=@c AND b.is_active=true
                 ORDER BY b.currency_code,b.bank_name,b.account_title
                """, c, tx))
            {
                cmd.Parameters.AddWithValue("t", tenant);
                cmd.Parameters.AddWithValue("c", companyId);
                cmd.Parameters.AddWithValue("asof", start);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var currency = r.GetString(3).Trim();
                    bankAccountCounts[currency] = bankAccountCounts.GetValueOrDefault(currency) + 1;
                    var statementDate = r.IsDBNull(4) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(4);
                    decimal? balance = r.IsDBNull(6) ? null : r.GetDecimal(6);

                    if (balance.HasValue)
                    {
                        bankTotals[currency] = bankTotals.GetValueOrDefault(currency) + balance.Value;
                        if (statementDate != start)
                            statementsNotOnAsOf[currency] = statementsNotOnAsOf.GetValueOrDefault(currency) + 1;
                    }
                    else
                    {
                        missingStatements[currency] = missingStatements.GetValueOrDefault(currency) + 1;
                    }

                    bank.Add(new
                    {
                        bankAccountId = r.GetGuid(0),
                        bankName = r.GetString(1),
                        accountTitle = r.GetString(2),
                        currencyCode = currency,
                        statementDate,
                        statementReference = r.IsDBNull(5) ? null : r.GetString(5),
                        closingBalance = balance?.ToString("0.################", CultureInfo.InvariantCulture)
                    });
                }
            }

            var invoiceExposure = new List<object>();
            var flowInputs = new List<CashFlowForecastInput>();
            await using (var cmd = new NpgsqlCommand("""
                WITH outstanding AS (
                    SELECT i.id,i.invoice_type,i.due_date,i.currency_code,
                           i.grand_total-coalesce(sum(s.amount),0) AS balance
                      FROM invoice_documents i
                      LEFT JOIN invoice_settlements s
                        ON s.tenant_id=i.tenant_id AND s.company_id=i.company_id
                       AND s.invoice_id=i.id
                       AND (
                           s.settlement_date<=@asof
                           OR EXISTS (
                               SELECT 1 FROM treasury_instrument_invoice_allocations a
                                WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id
                                  AND a.settlement_id=s.id
                           )
                       )
                       AND NOT EXISTS (
                           SELECT 1
                             FROM treasury_instrument_invoice_allocations a
                             JOIN treasury_instrument_invoice_allocation_reversals r
                               ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
                            WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
                       )
                     WHERE i.tenant_id=@t AND i.company_id=@c AND i.invoice_date<=@asof
                     GROUP BY i.id
                    HAVING i.grand_total-coalesce(sum(s.amount),0)>0
                )
                SELECT invoice_type,currency_code,
                       CASE WHEN due_date<@asof THEN 'OVERDUE'
                            WHEN due_date<=@asof+7 THEN 'DUE_1_7'
                            WHEN due_date<=@asof+30 THEN 'DUE_8_30'
                            WHEN due_date<=@asof+90 THEN 'DUE_31_90'
                            ELSE 'DUE_91_PLUS' END AS bucket,
                       count(*)::int,sum(balance)::numeric
                  FROM outstanding
                 WHERE due_date<=@until
                 GROUP BY invoice_type,currency_code,3
                 ORDER BY currency_code,invoice_type,3
                """, c, tx))
            {
                cmd.Parameters.AddWithValue("t", tenant);
                cmd.Parameters.AddWithValue("c", companyId);
                cmd.Parameters.AddWithValue("asof", start);
                cmd.Parameters.AddWithValue("until", end);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var type = r.GetString(0);
                    var currency = r.GetString(1).Trim();
                    var bucket = r.GetString(2);
                    var count = r.GetInt32(3);
                    var amount = r.GetDecimal(4);
                    var direction = type switch
                    {
                        "SALE" => CashFlowDirection.Inflow,
                        "PURCHASE" => CashFlowDirection.Outflow,
                        _ => throw new InvalidOperationException($"Unsupported invoice type '{type}' in cash forecast.")
                    };
                    flowInputs.Add(new(currency, bucket, direction, count, amount));
                    invoiceExposure.Add(new
                    {
                        type,
                        currencyCode = currency,
                        bucket,
                        count,
                        amount = amount.ToString("0.################", CultureInfo.InvariantCulture)
                    });
                }
            }

            var instrumentExposure = new List<object>();
            await using (var cmd = new NpgsqlCommand("""
                SELECT ti.instrument_type,ti.currency_code,
                       CASE WHEN ti.due_date<@asof THEN 'OVERDUE'
                            WHEN ti.due_date<=@asof+7 THEN 'DUE_1_7'
                            WHEN ti.due_date<=@asof+30 THEN 'DUE_8_30'
                            WHEN ti.due_date<=@asof+90 THEN 'DUE_31_90'
                            ELSE 'DUE_91_PLUS' END AS bucket,
                       ti.instrument_status,count(*)::int,sum(ti.amount)::numeric
                  FROM treasury_instruments ti
                 WHERE ti.tenant_id=@t AND ti.company_id=@c
                   AND ti.issue_date<=@asof AND ti.due_date<=@until
                   AND ((ti.instrument_type='RECEIVED' AND ti.instrument_status IN('RECEIVED','DEPOSITED'))
                     OR (ti.instrument_type='PAYABLE' AND ti.instrument_status='ISSUED'))
                 GROUP BY ti.instrument_type,ti.currency_code,3,ti.instrument_status
                 ORDER BY ti.currency_code,ti.instrument_type,3,ti.instrument_status
                """, c, tx))
            {
                cmd.Parameters.AddWithValue("t", tenant);
                cmd.Parameters.AddWithValue("c", companyId);
                cmd.Parameters.AddWithValue("asof", start);
                cmd.Parameters.AddWithValue("until", end);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    var type = r.GetString(0);
                    var currency = r.GetString(1).Trim();
                    var bucket = r.GetString(2);
                    var status = r.GetString(3);
                    var count = r.GetInt32(4);
                    var amount = r.GetDecimal(5);
                    var direction = type switch
                    {
                        "RECEIVED" => CashFlowDirection.Inflow,
                        "PAYABLE" => CashFlowDirection.Outflow,
                        _ => throw new InvalidOperationException($"Unsupported treasury instrument type '{type}' in cash forecast.")
                    };

                    // Allocated amounts already reduce the open invoice balance through an invoice settlement.
                    // Keep the full active instrument face value here so the allocated cash flow appears exactly once.
                    flowInputs.Add(new(currency, bucket, direction, count, amount));
                    instrumentExposure.Add(new
                    {
                        type,
                        currencyCode = currency,
                        bucket,
                        status,
                        count,
                        amount = amount.ToString("0.################", CultureInfo.InvariantCulture)
                    });
                }
            }

            var netBuckets = CashFlowForecastCalculator.Calculate(flowInputs);
            var netCashForecast = netBuckets.Select(item => new
            {
                currencyCode = item.CurrencyCode,
                bucket = item.Bucket,
                inflowCount = item.InflowCount,
                inflowAmount = item.InflowAmount.ToString("0.################", CultureInfo.InvariantCulture),
                outflowCount = item.OutflowCount,
                outflowAmount = item.OutflowAmount.ToString("0.################", CultureInfo.InvariantCulture),
                netAmount = item.NetAmount.ToString("0.################", CultureInfo.InvariantCulture)
            }).ToArray();

            var netByCurrency = netBuckets
                .GroupBy(item => item.CurrencyCode, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Sum(item => item.NetAmount), StringComparer.Ordinal);
            var currencies = bankAccountCounts.Keys
                .Union(netByCurrency.Keys, StringComparer.Ordinal)
                .OrderBy(currency => currency, StringComparer.Ordinal);
            var projectedCashPosition = currencies.Select(currency =>
            {
                var accountCount = bankAccountCounts.GetValueOrDefault(currency);
                var missingCount = missingStatements.GetValueOrDefault(currency);
                var dateMismatchCount = statementsNotOnAsOf.GetValueOrDefault(currency);
                var actualBalance = bankTotals.GetValueOrDefault(currency);
                var netFlow = netByCurrency.GetValueOrDefault(currency);
                var ready = accountCount > 0 && missingCount == 0 && dateMismatchCount == 0;
                var status = accountCount == 0 ? "NO_BANK_ACCOUNT"
                    : missingCount > 0 ? "MISSING_BANK_STATEMENT"
                    : dateMismatchCount > 0 ? "STATEMENT_DATE_MISMATCH"
                    : "PROJECTED";

                return new
                {
                    currencyCode = currency,
                    activeBankAccountCount = accountCount,
                    accountsWithoutStatement = missingCount,
                    accountsWithStatementNotOnAsOf = dateMismatchCount,
                    actualBankBalance = accountCount == 0 || missingCount == accountCount ? null : actualBalance.ToString("0.################", CultureInfo.InvariantCulture),
                    netExpectedFlow = netFlow.ToString("0.################", CultureInfo.InvariantCulture),
                    projectedBalance = ready
                        ? (actualBalance + netFlow).ToString("0.################", CultureInfo.InvariantCulture)
                        : null,
                    status
                };
            }).ToArray();

            await tx.CommitAsync(ct);
            return Results.Ok(new
            {
                asOf = start,
                until = end,
                horizonDays = days,
                actualBankBalances = bank,
                invoiceExposure,
                treasuryInstrumentExposure = instrumentExposure,
                netCashForecast,
                projectedCashPosition,
                statusBasis = "INSTRUMENT_STATUS_CURRENT_AT_QUERY_TIME",
                interpretation = "مانده فاکتور پس از تسویه‌های ثبت‌شده تا تاریخ مبنا و تخصیص‌های فعال محاسبه می‌شود؛ تخصیص معکوس‌شده دوباره به مانده فاکتور بازمی‌گردد. مبلغ کامل چک فعال نیز به‌عنوان جریان نقدی لحاظ می‌شود؛ تخصیص چک هم‌زمان یک تسویه برای فاکتور ایجاد می‌کند، بنابراین مبلغ تخصیص‌یافته در فاکتور و چک دوبار شمرده نمی‌شود. مانده پیش‌بینی‌شده فقط زمانی ارائه می‌شود که همه حساب‌های بانکی فعال در تاریخ مبنا صورت‌حساب داشته باشند. وضعیت ابزارهای خزانه بر اساس آخرین وضعیت ثبت‌شده در زمان گزارش است و تاریخچه وضعیت گذشته بازسازی نمی‌شود."
            });
        }).RequireAuthorization();
    }
}
