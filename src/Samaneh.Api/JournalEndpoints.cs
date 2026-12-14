using System.Security.Claims;
using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;

public static class JournalEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/journal-entries")
            .RequireAuthorization();

        group.MapGet("/", List);
        group.MapPost("/", CreateDraft);
        group.MapPost("/{journalId:guid}/submit", SubmitForApproval);
        group.MapPost("/{journalId:guid}/approve", Approve);
        group.MapPost("/{journalId:guid}/post", PostToLedger);
        group.MapPost("/{journalId:guid}/reverse", CreateReversalDraft);
        group.MapGet("/{journalId:guid}", GetById);
        group.MapGet("/{journalId:guid}/source-document", GetSourceDocument);
    }

    private static async Task<IResult> CreateDraft(
        Guid companyId,
        CreateJournalDraftRequest input,
        ClaimsPrincipal user,
        NpgsqlDataSource? ds,
        CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null)
            return Results.Unauthorized();

        var entryNumber = input.EntryNumber?.Trim();
        var currency = input.CurrencyCode?.Trim().ToUpperInvariant();
        var idempotencyKey = input.IdempotencyKey?.Trim();
        var description = input.Description?.Trim() ?? string.Empty;
        var lines = input.Lines;

        if (string.IsNullOrWhiteSpace(entryNumber) || entryNumber.Length > 50 ||
            string.IsNullOrWhiteSpace(currency) || currency.Length != 3 ||
            !currency.All(char.IsAsciiLetterUpper) ||
            string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 120 ||
            description.Length > 1000 || lines is null || lines.Count is < 2 or > 200)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["journal"] = ["شماره سند، ارز، کلید تکرارناپذیری و حداقل دو سطر معتبر الزامی است."]
            });
        }

        decimal debitTotal = 0m;
        decimal creditTotal = 0m;
        foreach (var line in lines)
        {
            if (line.AccountId == Guid.Empty || line.DebitAmount < 0m || line.CreditAmount < 0m ||
                (line.DebitAmount == 0m && line.CreditAmount == 0m) ||
                (line.DebitAmount > 0m && line.CreditAmount > 0m) ||
                (line.Description?.Length ?? 0) > 500)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["lines"] = ["هر سطر باید حساب معتبر و فقط یک مبلغ بدهکار یا بستانکار مثبت داشته باشد."]
                });
            }
            debitTotal += line.DebitAmount;
            creditTotal += line.CreditAmount;
        }

        if (debitTotal <= 0m || debitTotal != creditTotal)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["balance"] = ["جمع بدهکار و بستانکار سند باید برابر و بزرگ‌تر از صفر باشد."]
            });
        }

        var normalized = new
        {
            EntryNumber = entryNumber,
            EntryDate = input.EntryDate.ToString("yyyy-MM-dd"),
            input.FiscalPeriodId,
            input.BankStatementLineId,
            CurrencyCode = currency,
            Description = description,
            Lines = lines.Select(x => new
            {
                x.AccountId,
                x.DebitAmount,
                x.CreditAmount,
                Description = x.Description?.Trim() ?? string.Empty,
                x.FixedDetailId,
                DimensionIds = (x.DimensionIds ?? []).Distinct().OrderBy(id => id).ToArray()
            }).ToArray()
        };
        var fingerprint = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized)))).ToLowerInvariant();

        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);

        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_CREATE", ct))
            return Results.Forbid();

        // Drafts are recorded in the company's functional currency until explicit FX
        // valuation and revaluation workflows are implemented.
        await using (var period = new NpgsqlCommand("""
            SELECT p.period_status, p.starts_on, p.ends_on, co.functional_currency
              FROM fiscal_periods p
              JOIN companies co ON co.tenant_id=p.tenant_id AND co.id=p.company_id
             WHERE p.tenant_id=@tenant AND p.company_id=@company AND p.id=@period
            """, c, tx))
        {
            period.Parameters.AddWithValue("tenant", tenant);
            period.Parameters.AddWithValue("company", companyId);
            period.Parameters.AddWithValue("period", input.FiscalPeriodId);
            await using var reader = await period.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["fiscalPeriodId"] = ["دوره مالی متعلق به این شرکت نیست."] });

            var status = reader.GetString(0);
            var starts = reader.GetFieldValue<DateOnly>(1);
            var ends = reader.GetFieldValue<DateOnly>(2);
            var functionalCurrency = reader.GetString(3).Trim();

            if (status != "OPEN" || input.EntryDate < starts || input.EntryDate > ends)
                return Results.Conflict(new { error = "دوره مالی بسته است یا تاریخ سند خارج از بازه دوره قرار دارد." });
            if (!string.Equals(currency, functionalCurrency, StringComparison.Ordinal))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["currencyCode"] = ["تا زمان تکمیل گردش تسعیر، ارز سند باید با ارز عملیاتی شرکت یکسان باشد."] });
        }

        if (input.BankStatementLineId is Guid sourceBankLineId)
        {
            await using var source = new NpgsqlCommand("""
                SELECT l.amount,l.transaction_date,b.ledger_account_id,b.currency_code,
                       EXISTS(SELECT 1 FROM bank_reconciliation_matches m
                               WHERE m.tenant_id=l.tenant_id AND m.company_id=l.company_id
                                 AND m.bank_statement_line_id=l.id),
                       EXISTS(SELECT 1 FROM journal_entries j
                               WHERE j.tenant_id=l.tenant_id AND j.company_id=l.company_id
                                 AND j.source_bank_statement_line_id=l.id)
                  FROM bank_statement_lines l
                  JOIN bank_statements st ON st.tenant_id=l.tenant_id AND st.company_id=l.company_id AND st.id=l.statement_id
                  JOIN bank_accounts b ON b.tenant_id=st.tenant_id AND b.company_id=st.company_id AND b.id=st.bank_account_id
                 WHERE l.tenant_id=@tenant AND l.company_id=@company AND l.id=@line
                """, c, tx);
            source.Parameters.AddWithValue("tenant", tenant);
            source.Parameters.AddWithValue("company", companyId);
            source.Parameters.AddWithValue("line", sourceBankLineId);
            await using var sourceReader = await source.ExecuteReaderAsync(ct);
            if (!await sourceReader.ReadAsync(ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["bankStatementLineId"] = ["سطر بانکی متعلق به این شرکت نیست."] });
            var bankAmount = sourceReader.GetDecimal(0);
            var bankDate = sourceReader.GetFieldValue<DateOnly>(1);
            var bankAccountId = sourceReader.GetGuid(2);
            var bankCurrency = sourceReader.GetString(3).Trim();
            var alreadyMatched = sourceReader.GetBoolean(4);
            var alreadyDrafted = sourceReader.GetBoolean(5);
            await sourceReader.CloseAsync();
            if (alreadyMatched || alreadyDrafted)
                return Results.Conflict(new { error = "برای این سطر بانکی قبلاً تطبیق قطعی یا پیش‌نویس سند اصلاحی ثبت شده است." });
            var bankLines = lines.Where(x => x.AccountId == bankAccountId).ToArray();
            var validBankSide = bankLines.Length == 1 &&
                (bankAmount > 0m
                    ? bankLines[0].DebitAmount == bankAmount && bankLines[0].CreditAmount == 0m
                    : bankLines[0].CreditAmount == Math.Abs(bankAmount) && bankLines[0].DebitAmount == 0m);
            if (!validBankSide || input.EntryDate != bankDate || !string.Equals(currency, bankCurrency, StringComparison.Ordinal))
                return Results.ValidationProblem(new Dictionary<string, string[]> {
                    ["bankStatementLineId"] = ["سند باید دقیقاً مبلغ و جهت سطر بانکی، تاریخ تراکنش و ارز حساب بانکی را رعایت کند."]
                });
        }

        var accountIds = lines.Select(x => x.AccountId).Distinct().ToArray();
        var accountModes = new Dictionary<Guid, string>();
        await using (var accounts = new NpgsqlCommand("""
            SELECT id, detail_mode
              FROM accounts
             WHERE tenant_id=@tenant AND company_id=@company
               AND id = ANY(@ids) AND is_active=true AND is_postable=true
            """, c, tx))
        {
            accounts.Parameters.AddWithValue("tenant", tenant);
            accounts.Parameters.AddWithValue("company", companyId);
            accounts.Parameters.AddWithValue("ids", accountIds);
            await using var reader = await accounts.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                accountModes[reader.GetGuid(0)] = reader.GetString(1);
        }
        if (accountModes.Count != accountIds.Length)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["lines"] = ["تمام حساب‌های انتخاب‌شده باید در همین شرکت فعال و قابل ثبت باشند."] });

        foreach (var line in lines)
        {
            var dimensionIds = line.DimensionIds ?? [];
            if (dimensionIds.Any(id => id == Guid.Empty) || dimensionIds.Distinct().Count() != dimensionIds.Count)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["lines"] = ["شناسه‌های ابعاد تحلیلی نباید خالی یا تکراری باشند."] });

            var mode = accountModes[line.AccountId];
            var validAnalytics = mode switch
            {
                "FIXED" => line.FixedDetailId is Guid fixedId && fixedId != Guid.Empty && dimensionIds.Count == 0,
                "FLOATING" => line.FixedDetailId is null && dimensionIds.Count > 0,
                "NONE" => line.FixedDetailId is null && dimensionIds.Count == 0,
                _ => false
            };
            if (!validAnalytics)
                return Results.ValidationProblem(new Dictionary<string, string[]> {
                    ["lines"] = [$"اطلاعات تفصیلی سطر با نوع تفصیلی حساب {mode} سازگار نیست."]
                });
        }

        foreach (var line in lines)
        {
            if (line.FixedDetailId is Guid fixedDetailId)
            {
                await using var fixedCheck = new NpgsqlCommand("""
                    SELECT 1 FROM fixed_account_details
                     WHERE tenant_id=@tenant AND company_id=@company AND account_id=@account
                       AND id=@detail AND is_active=true
                    """, c, tx);
                fixedCheck.Parameters.AddWithValue("tenant", tenant);
                fixedCheck.Parameters.AddWithValue("company", companyId);
                fixedCheck.Parameters.AddWithValue("account", line.AccountId);
                fixedCheck.Parameters.AddWithValue("detail", fixedDetailId);
                if (await fixedCheck.ExecuteScalarAsync(ct) is null)
                    return Results.ValidationProblem(new Dictionary<string, string[]> {
                        ["lines"] = ["تفصیلی ثابت باید فعال و متعلق به همان حساب باشد."]
                    });
            }

            var dimensionIds = line.DimensionIds ?? [];
            if (dimensionIds.Count > 0)
            {
                await using var dimensionCheck = new NpgsqlCommand("""
                    SELECT count(*) FROM floating_dimensions
                     WHERE tenant_id=@tenant AND company_id=@company
                       AND id=ANY(@ids) AND is_active=true
                    """, c, tx);
                dimensionCheck.Parameters.AddWithValue("tenant", tenant);
                dimensionCheck.Parameters.AddWithValue("company", companyId);
                dimensionCheck.Parameters.AddWithValue("ids", dimensionIds.Distinct().ToArray());
                if (Convert.ToInt64(await dimensionCheck.ExecuteScalarAsync(ct)) != dimensionIds.Count)
                    return Results.ValidationProblem(new Dictionary<string, string[]> {
                        ["lines"] = ["تمام ابعاد شناور باید فعال و متعلق به همین شرکت باشند."]
                    });
            }
        }

        // A repeated key with identical content returns the original draft.
        // Reusing the same key for different content is rejected.
        await using (var existing = new NpgsqlCommand("""
            SELECT id, request_fingerprint
              FROM journal_entries
             WHERE tenant_id=@tenant AND company_id=@company AND idempotency_key=@key
            """, c, tx))
        {
            existing.Parameters.AddWithValue("tenant", tenant);
            existing.Parameters.AddWithValue("company", companyId);
            existing.Parameters.AddWithValue("key", idempotencyKey);
            await using var reader = await existing.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                var existingId = reader.GetGuid(0);
                var existingFingerprint = reader.IsDBNull(1) ? null : reader.GetString(1).Trim();
                await reader.CloseAsync();
                if (!string.Equals(existingFingerprint, fingerprint, StringComparison.Ordinal))
                    return Results.Conflict(new { error = "این کلید تکرارناپذیری قبلاً برای محتوای دیگری استفاده شده است." });
                return Results.Ok(new { id = existingId, status = "DRAFT", reused = true });
            }
        }

        var journalId = Guid.NewGuid();
        try
        {
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO journal_entries
                    (id,tenant_id,company_id,fiscal_period_id,entry_number,entry_date,currency_code,
                     entry_status,description,idempotency_key,request_fingerprint,created_by,source_bank_statement_line_id)
                VALUES
                    (@id,@tenant,@company,@period,@number,@date,@currency,
                     'DRAFT',@description,@key,@fingerprint,@actor,@bankLine)
                ON CONFLICT (tenant_id,company_id,idempotency_key) DO NOTHING
                RETURNING id
                """, c, tx))
            {
                insert.Parameters.AddWithValue("id", journalId);
                insert.Parameters.AddWithValue("tenant", tenant);
                insert.Parameters.AddWithValue("company", companyId);
                insert.Parameters.AddWithValue("period", input.FiscalPeriodId);
                insert.Parameters.AddWithValue("number", entryNumber);
                insert.Parameters.AddWithValue("date", input.EntryDate);
                insert.Parameters.AddWithValue("currency", currency);
                insert.Parameters.AddWithValue("description", description);
                insert.Parameters.AddWithValue("key", idempotencyKey);
                insert.Parameters.AddWithValue("fingerprint", fingerprint);
                insert.Parameters.AddWithValue("actor", actor);
                insert.Parameters.AddWithValue("bankLine", (object?)input.BankStatementLineId ?? DBNull.Value);
                var inserted = await insert.ExecuteScalarAsync(ct);
                if (inserted is null)
                {
                    await using var retry = new NpgsqlCommand("""
                        SELECT id, request_fingerprint FROM journal_entries
                         WHERE tenant_id=@tenant AND company_id=@company AND idempotency_key=@key
                        """, c, tx);
                    retry.Parameters.AddWithValue("tenant", tenant);
                    retry.Parameters.AddWithValue("company", companyId);
                    retry.Parameters.AddWithValue("key", idempotencyKey);
                    await using var reader = await retry.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct)) return Results.Conflict();
                    var existingId = reader.GetGuid(0);
                    var existingFingerprint = reader.IsDBNull(1) ? null : reader.GetString(1).Trim();
                    await reader.CloseAsync();
                    if (!string.Equals(existingFingerprint, fingerprint, StringComparison.Ordinal))
                        return Results.Conflict(new { error = "این کلید تکرارناپذیری هم‌زمان برای محتوای دیگری ثبت شده است." });
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { id = existingId, status = "DRAFT", reused = true });
                }
            }

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                Guid lineId;
                await using (var insertLine = new NpgsqlCommand("""
                    INSERT INTO journal_lines
                        (tenant_id,company_id,journal_entry_id,line_number,account_id,
                         debit_amount,credit_amount,description)
                    VALUES (@tenant,@company,@journal,@number,@account,@debit,@credit,@description)
                    RETURNING id
                    """, c, tx))
                {
                    insertLine.Parameters.AddWithValue("tenant", tenant);
                    insertLine.Parameters.AddWithValue("company", companyId);
                    insertLine.Parameters.AddWithValue("journal", journalId);
                    insertLine.Parameters.AddWithValue("number", i + 1);
                    insertLine.Parameters.AddWithValue("account", line.AccountId);
                    insertLine.Parameters.AddWithValue("debit", line.DebitAmount);
                    insertLine.Parameters.AddWithValue("credit", line.CreditAmount);
                    insertLine.Parameters.AddWithValue("description", line.Description?.Trim() ?? string.Empty);
                    lineId = (Guid)(await insertLine.ExecuteScalarAsync(ct)
                        ?? throw new InvalidOperationException("Journal line insert returned no identifier."));
                }

                if (line.FixedDetailId is Guid fixedDetailId)
                {
                    await using var fixedInsert = new NpgsqlCommand("""
                        INSERT INTO journal_line_fixed_details(tenant_id,company_id,journal_line_id,fixed_detail_id)
                        VALUES(@tenant,@company,@line,@detail)
                        """, c, tx);
                    fixedInsert.Parameters.AddWithValue("tenant", tenant);
                    fixedInsert.Parameters.AddWithValue("company", companyId);
                    fixedInsert.Parameters.AddWithValue("line", lineId);
                    fixedInsert.Parameters.AddWithValue("detail", fixedDetailId);
                    await fixedInsert.ExecuteNonQueryAsync(ct);
                }

                foreach (var dimensionId in (line.DimensionIds ?? []).Distinct())
                {
                    await using var dimensionInsert = new NpgsqlCommand("""
                        INSERT INTO journal_line_dimensions(tenant_id,company_id,journal_line_id,dimension_id)
                        VALUES(@tenant,@company,@line,@dimension)
                        """, c, tx);
                    dimensionInsert.Parameters.AddWithValue("tenant", tenant);
                    dimensionInsert.Parameters.AddWithValue("company", companyId);
                    dimensionInsert.Parameters.AddWithValue("line", lineId);
                    dimensionInsert.Parameters.AddWithValue("dimension", dimensionId);
                    await dimensionInsert.ExecuteNonQueryAsync(ct);
                }
            }

            await using (var audit = new NpgsqlCommand("""
                INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
                VALUES(@tenant,@company,@actor,'JOURNAL_DRAFT_CREATED','JOURNAL_ENTRY',@id,
                       jsonb_build_object('entryNumber',@number,'lineCount',@lineCount,
                                          'currency',@currency,'debitTotal',@total))
                """, c, tx))
            {
                audit.Parameters.AddWithValue("tenant", tenant);
                audit.Parameters.AddWithValue("company", companyId);
                audit.Parameters.AddWithValue("actor", actor);
                audit.Parameters.AddWithValue("id", journalId);
                audit.Parameters.AddWithValue("number", entryNumber);
                audit.Parameters.AddWithValue("lineCount", lines.Count);
                audit.Parameters.AddWithValue("currency", currency);
                audit.Parameters.AddWithValue("total", debitTotal);
                await audit.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return Results.Created($"/api/companies/{companyId}/journal-entries/{journalId}",
                new { id = journalId, entryNumber, status = "DRAFT", debitTotal, creditTotal, currency, reused = false });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "شماره سند تکراری است یا با یک درخواست هم‌زمان برخورد کرده است." });
        }
    }


    private static async Task<IResult> SubmitForApproval(
        Guid companyId, Guid journalId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_SUBMIT", ct)) return Results.Forbid();

        await using (var check = new NpgsqlCommand("""
            SELECT created_by, entry_status FROM journal_entries
             WHERE tenant_id=@tenant AND company_id=@company AND id=@id
             FOR UPDATE
            """, c, tx))
        {
            check.Parameters.AddWithValue("tenant", tenant);
            check.Parameters.AddWithValue("company", companyId);
            check.Parameters.AddWithValue("id", journalId);
            await using var reader = await check.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            var creator = reader.GetGuid(0);
            var status = reader.GetString(1);
            await reader.CloseAsync();
            if (creator != actor) return Results.Forbid();
            if (status != "DRAFT") return Results.Conflict(new { error = "فقط پیش‌نویس سند قابل ارسال برای تأیید است." });
        }

        await using (var update = new NpgsqlCommand("""
            UPDATE journal_entries
               SET entry_status='PENDING', submitted_by=@actor, submitted_at=now()
             WHERE tenant_id=@tenant AND company_id=@company AND id=@id AND entry_status='DRAFT'
            """, c, tx))
        {
            update.Parameters.AddWithValue("tenant", tenant);
            update.Parameters.AddWithValue("company", companyId);
            update.Parameters.AddWithValue("id", journalId);
            update.Parameters.AddWithValue("actor", actor);
            if (await update.ExecuteNonQueryAsync(ct) != 1) return Results.Conflict();
        }
        await WriteAudit(c, tx, tenant, companyId, actor, journalId, "JOURNAL_SUBMITTED_FOR_APPROVAL", ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { id = journalId, status = "PENDING" });
    }

    private static async Task<IResult> Approve(
        Guid companyId, Guid journalId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_APPROVE", ct)) return Results.Forbid();

        await using (var check = new NpgsqlCommand("""
            SELECT j.created_by, j.entry_status, p.period_status, p.starts_on, p.ends_on, j.entry_date
              FROM journal_entries j
              JOIN fiscal_periods p
                ON p.tenant_id=j.tenant_id AND p.company_id=j.company_id AND p.id=j.fiscal_period_id
             WHERE j.tenant_id=@tenant AND j.company_id=@company AND j.id=@id
             FOR UPDATE OF j, p
            """, c, tx))
        {
            check.Parameters.AddWithValue("tenant", tenant);
            check.Parameters.AddWithValue("company", companyId);
            check.Parameters.AddWithValue("id", journalId);
            await using var reader = await check.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            var creator = reader.GetGuid(0);
            var status = reader.GetString(1);
            var periodStatus = reader.GetString(2);
            var starts = reader.GetFieldValue<DateOnly>(3);
            var ends = reader.GetFieldValue<DateOnly>(4);
            var entryDate = reader.GetFieldValue<DateOnly>(5);
            await reader.CloseAsync();
            if (creator == actor) return Results.Forbid();
            if (status != "PENDING") return Results.Conflict(new { error = "فقط سند در انتظار تأیید قابل تأیید است." });
            if (periodStatus != "OPEN" || entryDate < starts || entryDate > ends)
                return Results.Conflict(new { error = "دوره مالی سند باز نیست یا تاریخ سند خارج از دوره است." });
        }

        await using (var validate = new NpgsqlCommand("""
            SELECT count(*), coalesce(sum(debit_amount),0), coalesce(sum(credit_amount),0),
                   count(*) FILTER (WHERE a.is_active AND a.is_postable)
              FROM journal_lines l
              JOIN accounts a
                ON a.tenant_id=l.tenant_id AND a.company_id=l.company_id AND a.id=l.account_id
             WHERE l.tenant_id=@tenant AND l.company_id=@company AND l.journal_entry_id=@id
            """, c, tx))
        {
            validate.Parameters.AddWithValue("tenant", tenant);
            validate.Parameters.AddWithValue("company", companyId);
            validate.Parameters.AddWithValue("id", journalId);
            await using var reader = await validate.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            var count = reader.GetInt64(0);
            var debit = reader.GetDecimal(1);
            var credit = reader.GetDecimal(2);
            var validAccounts = reader.GetInt64(3);
            if (count < 2 || debit <= 0m || debit != credit || validAccounts != count)
                return Results.Conflict(new { error = "توازن سند یا اعتبار حساب‌های آن برای تأیید معتبر نیست." });
        }

        await using (var update = new NpgsqlCommand("""
            UPDATE journal_entries
               SET entry_status='APPROVED', approved_by=@actor, approved_at=now()
             WHERE tenant_id=@tenant AND company_id=@company AND id=@id AND entry_status='PENDING'
            """, c, tx))
        {
            update.Parameters.AddWithValue("tenant", tenant);
            update.Parameters.AddWithValue("company", companyId);
            update.Parameters.AddWithValue("id", journalId);
            update.Parameters.AddWithValue("actor", actor);
            if (await update.ExecuteNonQueryAsync(ct) != 1) return Results.Conflict();
        }
        await WriteAudit(c, tx, tenant, companyId, actor, journalId, "JOURNAL_APPROVED", ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { id = journalId, status = "APPROVED" });
    }



    private static async Task<IResult> CreateReversalDraft(
        Guid companyId, Guid journalId, CreateReversalDraftRequest input,
        ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        var number = input.EntryNumber?.Trim();
        var key = input.IdempotencyKey?.Trim();
        var description = input.Description?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(number) || number.Length > 50 ||
            string.IsNullOrWhiteSpace(key) || key.Length > 120 || description.Length > 1000 ||
            input.FiscalPeriodId == Guid.Empty)
            return Results.ValidationProblem(new Dictionary<string,string[]> {
                ["reversal"] = ["شماره سند، کلید تکرارناپذیری و دوره مالی معتبر الزامی است."]
            });

        var normalized = new {
            SourceJournalId = journalId, EntryNumber = number,
            EntryDate = input.EntryDate.ToString("yyyy-MM-dd"),
            input.FiscalPeriodId, Description = description
        };
        var fingerprint = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized)))).ToLowerInvariant();

        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_REVERSE", ct)) return Results.Forbid();

        string currency;
        await using (var source = new NpgsqlCommand("""
            SELECT entry_status, currency_code
              FROM journal_entries
             WHERE tenant_id=@tenant AND company_id=@company AND id=@id
             FOR UPDATE
            """, c, tx))
        {
            source.Parameters.AddWithValue("tenant",tenant);
            source.Parameters.AddWithValue("company",companyId);
            source.Parameters.AddWithValue("id",journalId);
            await using var reader = await source.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            var status = reader.GetString(0);
            currency = reader.GetString(1).Trim();
            await reader.CloseAsync();
            if (status != "POSTED")
                return Results.Conflict(new { error = "فقط سند ثبت‌شده در دفتر کل قابل تهیه سند معکوس است." });
        }

        await using (var existing = new NpgsqlCommand("""
            SELECT idempotency_key, request_fingerprint, id, entry_status
              FROM journal_entries
             WHERE tenant_id=@tenant AND company_id=@company AND reversal_of_journal_id=@source
            """, c, tx))
        {
            existing.Parameters.AddWithValue("tenant",tenant);
            existing.Parameters.AddWithValue("company",companyId);
            existing.Parameters.AddWithValue("source",journalId);
            await using var reader = await existing.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                var oldKey = reader.GetString(0);
                var oldFingerprint = reader.IsDBNull(1) ? null : reader.GetString(1).Trim();
                var oldId = reader.GetGuid(2);
                var oldStatus = reader.GetString(3);
                await reader.CloseAsync();
                if (oldKey == key && oldFingerprint == fingerprint)
                {
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { id=oldId, status=oldStatus, reused=true });
                }
                return Results.Conflict(new { error = "برای این سند قبلاً سند معکوس ایجاد شده است؛ از همان سند استفاده کنید." });
            }
        }

        await using (var period = new NpgsqlCommand("""
            SELECT p.period_status,p.starts_on,p.ends_on,co.functional_currency
              FROM fiscal_periods p
              JOIN companies co ON co.tenant_id=p.tenant_id AND co.id=p.company_id
             WHERE p.tenant_id=@tenant AND p.company_id=@company AND p.id=@period
            """, c, tx))
        {
            period.Parameters.AddWithValue("tenant",tenant);
            period.Parameters.AddWithValue("company",companyId);
            period.Parameters.AddWithValue("period",input.FiscalPeriodId);
            await using var reader = await period.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.ValidationProblem(
                new Dictionary<string,string[]> { ["fiscalPeriodId"]=["دوره مالی متعلق به این شرکت نیست."] });
            var status=reader.GetString(0);
            var starts=reader.GetFieldValue<DateOnly>(1);
            var ends=reader.GetFieldValue<DateOnly>(2);
            var functional=reader.GetString(3).Trim();
            if(status!="OPEN" || input.EntryDate<starts || input.EntryDate>ends)
                return Results.Conflict(new { error="دوره مالی جدید باز نیست یا تاریخ سند خارج از محدوده آن است." });
            if(currency!=functional)
                return Results.Conflict(new { error="ارز سند مبدأ با ارز عملیاتی شرکت برابر نیست؛ مسیر تسعیر/اصلاح ارزی هنوز تکمیل نشده است." });
        }

        long sourceLines;
        decimal debit;
        decimal credit;
        await using (var totals = new NpgsqlCommand("""
            SELECT count(*),coalesce(sum(debit_amount),0),coalesce(sum(credit_amount),0)
              FROM journal_lines
             WHERE tenant_id=@tenant AND company_id=@company AND journal_entry_id=@source
            """, c, tx))
        {
            totals.Parameters.AddWithValue("tenant",tenant);
            totals.Parameters.AddWithValue("company",companyId);
            totals.Parameters.AddWithValue("source",journalId);
            await using var reader=await totals.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            sourceLines=reader.GetInt64(0);
            debit=reader.GetDecimal(1);
            credit=reader.GetDecimal(2);
        }
        if(sourceLines<2 || debit<=0m || debit!=credit)
            return Results.Conflict(new { error="سند مبدأ از نظر تعداد سطر یا توازن قابل معکوس‌سازی نیست." });

        var reversalId=Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO journal_entries
                (id,tenant_id,company_id,fiscal_period_id,entry_number,entry_date,currency_code,
                 entry_status,description,idempotency_key,request_fingerprint,created_by,reversal_of_journal_id)
            VALUES
                (@id,@tenant,@company,@period,@number,@date,@currency,
                 'DRAFT',@description,@key,@fingerprint,@actor,@source)
            """, c, tx))
        {
            insert.Parameters.AddWithValue("id",reversalId);
            insert.Parameters.AddWithValue("tenant",tenant);
            insert.Parameters.AddWithValue("company",companyId);
            insert.Parameters.AddWithValue("period",input.FiscalPeriodId);
            insert.Parameters.AddWithValue("number",number);
            insert.Parameters.AddWithValue("date",input.EntryDate);
            insert.Parameters.AddWithValue("currency",currency);
            insert.Parameters.AddWithValue("description",string.IsNullOrWhiteSpace(description)
                ? $"سند معکوس سند {journalId}" : description);
            insert.Parameters.AddWithValue("key",key);
            insert.Parameters.AddWithValue("fingerprint",fingerprint);
            insert.Parameters.AddWithValue("actor",actor);
            insert.Parameters.AddWithValue("source",journalId);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await using (var copy = new NpgsqlCommand("""
            INSERT INTO journal_lines
                (tenant_id,company_id,journal_entry_id,line_number,account_id,debit_amount,credit_amount,description)
            SELECT tenant_id,company_id,@reversal,
                   row_number() OVER (ORDER BY line_number)::integer,
                   account_id,credit_amount,debit_amount,
                   CASE WHEN description='' THEN 'سطر معکوس' ELSE 'معکوس: ' || description END
              FROM journal_lines
             WHERE tenant_id=@tenant AND company_id=@company AND journal_entry_id=@source
             ORDER BY line_number
            """, c, tx))
        {
            copy.Parameters.AddWithValue("reversal",reversalId);
            copy.Parameters.AddWithValue("tenant",tenant);
            copy.Parameters.AddWithValue("company",companyId);
            copy.Parameters.AddWithValue("source",journalId);
            if(await copy.ExecuteNonQueryAsync(ct)!=sourceLines) return Results.Conflict();
        }

        await using (var copyFixed = new NpgsqlCommand("""
            INSERT INTO journal_line_fixed_details(tenant_id,company_id,journal_line_id,fixed_detail_id)
            SELECT n.tenant_id,n.company_id,n.id,f.fixed_detail_id
              FROM journal_lines old
              JOIN journal_line_fixed_details f
                ON f.tenant_id=old.tenant_id AND f.company_id=old.company_id AND f.journal_line_id=old.id
              JOIN journal_lines n
                ON n.tenant_id=old.tenant_id AND n.company_id=old.company_id
               AND n.journal_entry_id=@reversal AND n.line_number=old.line_number
             WHERE old.tenant_id=@tenant AND old.company_id=@company AND old.journal_entry_id=@source
            """, c, tx))
        {
            copyFixed.Parameters.AddWithValue("reversal",reversalId);
            copyFixed.Parameters.AddWithValue("tenant",tenant);
            copyFixed.Parameters.AddWithValue("company",companyId);
            copyFixed.Parameters.AddWithValue("source",journalId);
            await copyFixed.ExecuteNonQueryAsync(ct);
        }

        await using (var copyFloating = new NpgsqlCommand("""
            INSERT INTO journal_line_dimensions(tenant_id,company_id,journal_line_id,dimension_id)
            SELECT n.tenant_id,n.company_id,n.id,d.dimension_id
              FROM journal_lines old
              JOIN journal_line_dimensions d
                ON d.tenant_id=old.tenant_id AND d.company_id=old.company_id AND d.journal_line_id=old.id
              JOIN journal_lines n
                ON n.tenant_id=old.tenant_id AND n.company_id=old.company_id
               AND n.journal_entry_id=@reversal AND n.line_number=old.line_number
             WHERE old.tenant_id=@tenant AND old.company_id=@company AND old.journal_entry_id=@source
            """, c, tx))
        {
            copyFloating.Parameters.AddWithValue("reversal",reversalId);
            copyFloating.Parameters.AddWithValue("tenant",tenant);
            copyFloating.Parameters.AddWithValue("company",companyId);
            copyFloating.Parameters.AddWithValue("source",journalId);
            await copyFloating.ExecuteNonQueryAsync(ct);
        }

        await WriteAudit(c,tx,tenant,companyId,actor,reversalId,"JOURNAL_REVERSAL_DRAFT_CREATED",ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/companies/{companyId}/journal-entries/{reversalId}",
            new { id=reversalId, sourceJournalId=journalId, status="DRAFT", lineCount=sourceLines,
                  debitTotal=debit, creditTotal=credit, currency, reused=false });
    }

    private static async Task<IResult> PostToLedger(
        Guid companyId, Guid journalId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_POST", ct)) return Results.Forbid();

        Guid creator;
        Guid approver;
        Guid periodId;
        DateOnly entryDate;
        string currency;
        string periodStatus;
        await using (var check = new NpgsqlCommand("""
            SELECT j.created_by, j.approved_by, j.fiscal_period_id, j.entry_date,
                   j.currency_code, j.entry_status, p.period_status, p.starts_on, p.ends_on
              FROM journal_entries j
              JOIN fiscal_periods p
                ON p.tenant_id=j.tenant_id AND p.company_id=j.company_id AND p.id=j.fiscal_period_id
             WHERE j.tenant_id=@tenant AND j.company_id=@company AND j.id=@id
             FOR UPDATE OF j, p
            """, c, tx))
        {
            check.Parameters.AddWithValue("tenant", tenant);
            check.Parameters.AddWithValue("company", companyId);
            check.Parameters.AddWithValue("id", journalId);
            await using var reader = await check.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            creator = reader.GetGuid(0);
            approver = reader.GetGuid(1);
            periodId = reader.GetGuid(2);
            entryDate = reader.GetFieldValue<DateOnly>(3);
            currency = reader.GetString(4).Trim();
            var status = reader.GetString(5);
            periodStatus = reader.GetString(6);
            var starts = reader.GetFieldValue<DateOnly>(7);
            var ends = reader.GetFieldValue<DateOnly>(8);
            await reader.CloseAsync();

            if (status != "APPROVED")
                return Results.Conflict(new { error = "فقط سند تأییدشده قابل ثبت در دفتر کل است." });
            if (actor == creator || actor == approver)
                return Results.Forbid();
            if (periodStatus != "OPEN" || entryDate < starts || entryDate > ends)
                return Results.Conflict(new { error = "دوره مالی باز نیست یا تاریخ سند خارج از محدوده دوره است." });
        }

        long lineCount;
        decimal debit;
        decimal credit;
        long validAccounts;
        await using (var validate = new NpgsqlCommand("""
            SELECT count(*), coalesce(sum(l.debit_amount),0), coalesce(sum(l.credit_amount),0),
                   count(*) FILTER (WHERE a.is_active=true AND a.is_postable=true)
              FROM journal_lines l
              JOIN accounts a
                ON a.tenant_id=l.tenant_id AND a.company_id=l.company_id AND a.id=l.account_id
             WHERE l.tenant_id=@tenant AND l.company_id=@company AND l.journal_entry_id=@id
            """, c, tx))
        {
            validate.Parameters.AddWithValue("tenant", tenant);
            validate.Parameters.AddWithValue("company", companyId);
            validate.Parameters.AddWithValue("id", journalId);
            await using var reader = await validate.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            lineCount = reader.GetInt64(0);
            debit = reader.GetDecimal(1);
            credit = reader.GetDecimal(2);
            validAccounts = reader.GetInt64(3);
        }

        if (lineCount < 2 || debit <= 0m || debit != credit || validAccounts != lineCount)
            return Results.Conflict(new { error = "توازن سند یا وضعیت حساب‌های آن معتبر نیست؛ ثبت دفتر کل انجام نشد." });

        // Budget control evaluates only approved budgets and already-posted general-ledger actuals.
        var budgetMode = "WARN";
        decimal budgetTolerance = 0m;
        var applyToRevenue = false;
        await using (var policy = new NpgsqlCommand("SELECT control_mode,tolerance_percent,apply_to_revenue FROM budget_control_policies WHERE tenant_id=@tenant AND company_id=@company", c, tx))
        {
            policy.Parameters.AddWithValue("tenant", tenant);
            policy.Parameters.AddWithValue("company", companyId);
            await using var reader = await policy.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                budgetMode = reader.GetString(0);
                budgetTolerance = reader.GetDecimal(1);
                applyToRevenue = reader.GetBoolean(2);
            }
        }

        var budgetGroups = new List<(Guid AccountId, Guid? CostCenterId, Guid? CostElementId, string AccountClass, decimal Delta)>();
        await using (var groups = new NpgsqlCommand("""
            SELECT l.account_id,l.cost_center_id,l.cost_element_id,a.account_class,
                   sum(CASE WHEN a.account_class='EXPENSE' THEN l.debit_amount-l.credit_amount
                            ELSE l.credit_amount-l.debit_amount END)
              FROM journal_lines l
              JOIN accounts a ON a.tenant_id=l.tenant_id AND a.company_id=l.company_id AND a.id=l.account_id
             WHERE l.tenant_id=@tenant AND l.company_id=@company AND l.journal_entry_id=@id
               AND a.account_class IN('EXPENSE','REVENUE')
             GROUP BY l.account_id,l.cost_center_id,l.cost_element_id,a.account_class
            """, c, tx))
        {
            groups.Parameters.AddWithValue("tenant", tenant);
            groups.Parameters.AddWithValue("company", companyId);
            groups.Parameters.AddWithValue("id", journalId);
            await using var reader = await groups.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                budgetGroups.Add((reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3), reader.GetDecimal(4)));
        }

        var budgetWarnings = new List<object>();
        var budgetBlocked = false;
        foreach (var group in budgetGroups)
        {
            if (group.AccountClass == "REVENUE" && !applyToRevenue) continue;

            decimal approvedBudget;
            await using (var budgetQuery = new NpgsqlCommand("""
                SELECT coalesce(sum(bl.budget_amount),0)
                  FROM budget_lines bl
                  JOIN budget_headers bh ON bh.tenant_id=bl.tenant_id AND bh.company_id=bl.company_id AND bh.id=bl.budget_id
                 WHERE bl.tenant_id=@tenant AND bl.company_id=@company AND bh.budget_status='APPROVED'
                   AND bl.fiscal_period_id=@period AND bl.account_id=@account
                   AND bl.cost_center_id IS NOT DISTINCT FROM @center
                   AND bl.cost_element_id IS NOT DISTINCT FROM @element
                """, c, tx))
            {
                budgetQuery.Parameters.AddWithValue("tenant", tenant);
                budgetQuery.Parameters.AddWithValue("company", companyId);
                budgetQuery.Parameters.AddWithValue("period", periodId);
                budgetQuery.Parameters.AddWithValue("account", group.AccountId);
                budgetQuery.Parameters.AddWithValue("center", (object?)group.CostCenterId ?? DBNull.Value);
                budgetQuery.Parameters.AddWithValue("element", (object?)group.CostElementId ?? DBNull.Value);
                approvedBudget = Convert.ToDecimal(await budgetQuery.ExecuteScalarAsync(ct));
            }
            if (approvedBudget <= 0m) continue;

            decimal postedActual;
            await using (var actualQuery = new NpgsqlCommand("""
                SELECT coalesce(sum(CASE WHEN @class='EXPENSE' THEN gl.debit_amount-gl.credit_amount
                                         ELSE gl.credit_amount-gl.debit_amount END),0)
                  FROM general_ledger_lines gl
                  JOIN journal_lines posted_line
                    ON posted_line.tenant_id=gl.tenant_id AND posted_line.company_id=gl.company_id
                   AND posted_line.id=gl.journal_line_id
                 WHERE gl.tenant_id=@tenant AND gl.company_id=@company AND gl.fiscal_period_id=@period
                   AND posted_line.account_id=@account
                   AND posted_line.cost_center_id IS NOT DISTINCT FROM @center
                   AND posted_line.cost_element_id IS NOT DISTINCT FROM @element
                """, c, tx))
            {
                actualQuery.Parameters.AddWithValue("class", group.AccountClass);
                actualQuery.Parameters.AddWithValue("tenant", tenant);
                actualQuery.Parameters.AddWithValue("company", companyId);
                actualQuery.Parameters.AddWithValue("period", periodId);
                actualQuery.Parameters.AddWithValue("account", group.AccountId);
                actualQuery.Parameters.AddWithValue("center", (object?)group.CostCenterId ?? DBNull.Value);
                actualQuery.Parameters.AddWithValue("element", (object?)group.CostElementId ?? DBNull.Value);
                postedActual = Convert.ToDecimal(await actualQuery.ExecuteScalarAsync(ct));
            }

            var proposedActual = postedActual + group.Delta;
            var threshold = group.AccountClass == "EXPENSE"
                ? approvedBudget * (1m + budgetTolerance / 100m)
                : approvedBudget * (1m - budgetTolerance / 100m);
            var exceeded = group.AccountClass == "EXPENSE" ? proposedActual > threshold : proposedActual < threshold;
            if (!exceeded) continue;
            var variance = group.AccountClass == "EXPENSE" ? proposedActual - threshold : threshold - proposedActual;
            await using (var eventInsert = new NpgsqlCommand("""
                INSERT INTO budget_control_events
                    (id,tenant_id,company_id,journal_entry_id,fiscal_period_id,account_id,cost_center_id,cost_element_id,
                     account_class,budget_amount,posted_actual,proposed_actual,threshold_amount,variance_amount,control_action,actor_id)
                VALUES(@id,@tenant,@company,@journal,@period,@account,@center,@element,@class,@budget,@actual,@proposed,@threshold,@variance,@action,@actor)
                """, c, tx))
            {
                eventInsert.Parameters.AddWithValue("id", Guid.NewGuid());
                eventInsert.Parameters.AddWithValue("tenant", tenant);
                eventInsert.Parameters.AddWithValue("company", companyId);
                eventInsert.Parameters.AddWithValue("journal", journalId);
                eventInsert.Parameters.AddWithValue("period", periodId);
                eventInsert.Parameters.AddWithValue("account", group.AccountId);
                eventInsert.Parameters.AddWithValue("center", (object?)group.CostCenterId ?? DBNull.Value);
                eventInsert.Parameters.AddWithValue("element", (object?)group.CostElementId ?? DBNull.Value);
                eventInsert.Parameters.AddWithValue("class", group.AccountClass);
                eventInsert.Parameters.AddWithValue("budget", approvedBudget);
                eventInsert.Parameters.AddWithValue("actual", postedActual);
                eventInsert.Parameters.AddWithValue("proposed", proposedActual);
                eventInsert.Parameters.AddWithValue("threshold", threshold);
                eventInsert.Parameters.AddWithValue("variance", variance);
                eventInsert.Parameters.AddWithValue("action", budgetMode);
                eventInsert.Parameters.AddWithValue("actor", actor);
                await eventInsert.ExecuteNonQueryAsync(ct);
            }
            budgetWarnings.Add(new { accountId = group.AccountId, costCenterId = group.CostCenterId,
                costElementId = group.CostElementId, accountClass = group.AccountClass,
                budget = approvedBudget, postedActual, proposedActual, threshold, variance, action = budgetMode });
            if (budgetMode == "BLOCK") budgetBlocked = true;
        }

        if (budgetBlocked)
        {
            await tx.CommitAsync(ct);
            return Results.Conflict(new { error = "ثبت سند باعث عبور از سقف بودجه مصوب می‌شود؛ سند به دفتر کل منتقل نشد.",
                budgetWarnings });
        }

        // The source journal, ledger rows, status change and audit event commit or roll back together.
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO general_ledger_lines
                (tenant_id,company_id,fiscal_period_id,journal_entry_id,journal_line_id,
                 account_id,entry_date,currency_code,debit_amount,credit_amount,posted_by)
            SELECT l.tenant_id,l.company_id,@period,j.id,l.id,l.account_id,j.entry_date,
                   j.currency_code,l.debit_amount,l.credit_amount,@actor
              FROM journal_lines l
              JOIN journal_entries j
                ON j.tenant_id=l.tenant_id AND j.company_id=l.company_id AND j.id=l.journal_entry_id
             WHERE l.tenant_id=@tenant AND l.company_id=@company AND j.id=@id
            """, c, tx))
        {
            insert.Parameters.AddWithValue("period", periodId);
            insert.Parameters.AddWithValue("actor", actor);
            insert.Parameters.AddWithValue("tenant", tenant);
            insert.Parameters.AddWithValue("company", companyId);
            insert.Parameters.AddWithValue("id", journalId);
            if (await insert.ExecuteNonQueryAsync(ct) != lineCount)
                return Results.Conflict(new { error = "تعداد سطرهای انتقال‌یافته به دفتر کل با سند مبدأ برابر نیست." });
        }

        await using (var update = new NpgsqlCommand("""
            UPDATE journal_entries
               SET entry_status='POSTED', posted_by=@actor, posted_at=now()
             WHERE tenant_id=@tenant AND company_id=@company AND id=@id AND entry_status='APPROVED'
            """, c, tx))
        {
            update.Parameters.AddWithValue("actor", actor);
            update.Parameters.AddWithValue("tenant", tenant);
            update.Parameters.AddWithValue("company", companyId);
            update.Parameters.AddWithValue("id", journalId);
            if (await update.ExecuteNonQueryAsync(ct) != 1) return Results.Conflict();
        }

        await WriteAudit(c, tx, tenant, companyId, actor, journalId, "JOURNAL_POSTED_TO_GENERAL_LEDGER", ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { id = journalId, status = "POSTED", ledgerLines = lineCount, debitTotal = debit, creditTotal = credit, currency, budgetWarnings });
    }

    private static async Task<IResult> List(
        Guid companyId, string? status, int? take, ClaimsPrincipal user,
        NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null)
            return Results.Unauthorized();

        var normalizedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        if (normalizedStatus is not null &&
            !new[] { "DRAFT", "PENDING", "APPROVED", "POSTED", "REJECTED", "REVERSED" }.Contains(normalizedStatus))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = ["وضعیت سند معتبر نیست."]
            });

        var pageSize = Math.Clamp(take ?? 50, 1, 100);
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_READ", ct))
            return Results.Forbid();

        await using var cmd = new NpgsqlCommand("""
            SELECT j.id, j.entry_number, j.entry_date, j.currency_code, j.entry_status,
                   j.description, j.fiscal_period_id, p.period_code,
                   COALESCE(SUM(l.debit_amount), 0)::numeric(28,8)::text,
                   COALESCE(SUM(l.credit_amount), 0)::numeric(28,8)::text,
                   j.created_at, j.created_by, j.submitted_by, j.submitted_at,
                   j.approved_by, j.approved_at, j.posted_by, j.posted_at,
                   CASE
                     WHEN j.source_invoice_id IS NOT NULL THEN 'INVOICE'
                     WHEN j.source_invoice_settlement_id IS NOT NULL THEN 'INVOICE_SETTLEMENT'
                     WHEN j.source_treasury_instrument_id IS NOT NULL THEN 'TREASURY_INSTRUMENT'
                     WHEN j.source_bank_statement_line_id IS NOT NULL THEN 'BANK_STATEMENT_LINE'
                     ELSE 'MANUAL'
                   END AS source_type,
                   COALESCE(j.source_invoice_id,j.source_invoice_settlement_id,
                            j.source_treasury_instrument_id,j.source_bank_statement_line_id) AS source_id
              FROM journal_entries j
              JOIN fiscal_periods p
                ON p.tenant_id=j.tenant_id AND p.company_id=j.company_id AND p.id=j.fiscal_period_id
              LEFT JOIN journal_lines l
                ON l.tenant_id=j.tenant_id AND l.company_id=j.company_id AND l.journal_entry_id=j.id
             WHERE j.tenant_id=@tenant AND j.company_id=@company
               AND (@status IS NULL OR j.entry_status=@status)
             GROUP BY j.id, p.period_code
             ORDER BY j.entry_date DESC, j.created_at DESC, j.entry_number DESC
             LIMIT @take
            """, c, tx);
        cmd.Parameters.AddWithValue("tenant", tenant);
        cmd.Parameters.AddWithValue("company", companyId);
        cmd.Parameters.AddWithValue("status", (object?)normalizedStatus ?? DBNull.Value);
        cmd.Parameters.AddWithValue("take", pageSize);

        var rows = new List<object>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new {
                    id = reader.GetGuid(0),
                    entryNumber = reader.GetString(1),
                    entryDate = reader.GetFieldValue<DateOnly>(2),
                    currency = reader.GetString(3),
                    status = reader.GetString(4),
                    description = reader.GetString(5),
                    fiscalPeriodId = reader.GetGuid(6),
                    periodCode = reader.GetString(7),
                    debitTotal = reader.GetString(8),
                    creditTotal = reader.GetString(9),
                     createdAt = reader.GetFieldValue<DateTimeOffset>(10),
                     createdBy = reader.GetGuid(11),
                     submittedBy = reader.IsDBNull(12) ? (Guid?)null : reader.GetGuid(12),
                     submittedAt = reader.IsDBNull(13) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(13),
                     approvedBy = reader.IsDBNull(14) ? (Guid?)null : reader.GetGuid(14),
                     approvedAt = reader.IsDBNull(15) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(15),
                     postedBy = reader.IsDBNull(16) ? (Guid?)null : reader.GetGuid(16),
                     postedAt = reader.IsDBNull(17) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(17),
                     sourceType = reader.GetString(18),
                     sourceId = reader.IsDBNull(19) ? (Guid?)null : reader.GetGuid(19)
                });
            }
        }
        await tx.CommitAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> GetSourceDocument(
        Guid companyId, Guid journalId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_READ", ct))
            return Results.Forbid();

        await using var cmd = new NpgsqlCommand("""
            SELECT jsonb_build_object(
                'sourceType', CASE
                    WHEN j.source_invoice_id IS NOT NULL THEN 'INVOICE'
                    WHEN j.source_invoice_settlement_id IS NOT NULL THEN 'INVOICE_SETTLEMENT'
                    WHEN j.source_treasury_instrument_id IS NOT NULL THEN 'TREASURY_INSTRUMENT'
                    WHEN j.source_bank_statement_line_id IS NOT NULL THEN 'BANK_STATEMENT_LINE'
                    ELSE 'MANUAL' END,
                'sourceId', COALESCE(j.source_invoice_id,j.source_invoice_settlement_id,
                                     j.source_treasury_instrument_id,j.source_bank_statement_line_id),
                'documentNumber', COALESCE(i.invoice_number,si.invoice_number,ti.instrument_number,bs.statement_reference),
                'documentType', COALESCE(i.invoice_type,si.invoice_type,ti.instrument_type),
                'documentDate', COALESCE(i.invoice_date,si.invoice_date,ti.issue_date,bl.transaction_date),
                'dueDate', COALESCE(i.due_date,si.due_date,ti.due_date),
                'amount', COALESCE(i.grand_total, s.amount, ti.amount, bl.amount)::numeric(28,8)::text,
                'currency', COALESCE(i.currency_code,si.currency_code,ti.currency_code,ba.currency_code),
                'counterparty', COALESCE(ip.display_name,sip.display_name,tp.display_name),
                'reference', COALESCE(s.reference,ti.instrument_number,bl.bank_reference,''),
                'status', COALESCE(ti.instrument_status,CASE WHEN bl.id IS NOT NULL THEN 'IMPORTED' END),
                'description', COALESCE(i.description,si.description,ti.description,bl.description,''),
                'bankName', COALESCE(ti.bank_name,ba.bank_name),
                'bankAccountTitle', ba.account_title
            )::text
              FROM journal_entries j
              LEFT JOIN invoice_documents i
                ON i.tenant_id=j.tenant_id AND i.company_id=j.company_id AND i.id=j.source_invoice_id
              LEFT JOIN business_partners ip
                ON ip.tenant_id=i.tenant_id AND ip.company_id=i.company_id AND ip.id=i.partner_id
              LEFT JOIN invoice_settlements s
                ON s.tenant_id=j.tenant_id AND s.company_id=j.company_id AND s.id=j.source_invoice_settlement_id
              LEFT JOIN invoice_documents si
                ON si.tenant_id=s.tenant_id AND si.company_id=s.company_id AND si.id=s.invoice_id
              LEFT JOIN business_partners sip
                ON sip.tenant_id=si.tenant_id AND sip.company_id=si.company_id AND sip.id=si.partner_id
              LEFT JOIN treasury_instruments ti
                ON ti.tenant_id=j.tenant_id AND ti.company_id=j.company_id AND ti.id=j.source_treasury_instrument_id
              LEFT JOIN business_partners tp
                ON tp.tenant_id=ti.tenant_id AND tp.company_id=ti.company_id AND tp.id=ti.partner_id
              LEFT JOIN bank_statement_lines bl
                ON bl.tenant_id=j.tenant_id AND bl.company_id=j.company_id AND bl.id=j.source_bank_statement_line_id
              LEFT JOIN bank_statements bs
                ON bs.tenant_id=bl.tenant_id AND bs.company_id=bl.company_id AND bs.id=bl.statement_id
              LEFT JOIN bank_accounts ba
                ON ba.tenant_id=bs.tenant_id AND ba.company_id=bs.company_id AND ba.id=bs.bank_account_id
             WHERE j.tenant_id=@tenant AND j.company_id=@company AND j.id=@id
            """, c, tx);
        cmd.Parameters.AddWithValue("tenant", tenant);
        cmd.Parameters.AddWithValue("company", companyId);
        cmd.Parameters.AddWithValue("id", journalId);
        var raw = await cmd.ExecuteScalarAsync(ct);
        if (raw is null) return Results.NotFound();
        using var document = JsonDocument.Parse((string)raw);
        var source = document.RootElement.Clone();
        await tx.CommitAsync(ct);
        return Results.Ok(source);
    }

    private static async Task<IResult> GetById(
        Guid companyId, Guid journalId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_READ", ct)) return Results.Forbid();

        object? header;
        await using (var cmd = new NpgsqlCommand("""
            SELECT id, entry_number, entry_date, currency_code, entry_status, description,
                   created_by, submitted_by, submitted_at, approved_by, approved_at, posted_by, posted_at, created_at
              FROM journal_entries
             WHERE tenant_id=@tenant AND company_id=@company AND id=@id
            """, c, tx))
        {
            cmd.Parameters.AddWithValue("tenant", tenant);
            cmd.Parameters.AddWithValue("company", companyId);
            cmd.Parameters.AddWithValue("id", journalId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            header = new {
                id=reader.GetGuid(0), entryNumber=reader.GetString(1), entryDate=reader.GetFieldValue<DateOnly>(2),
                currency=reader.GetString(3), status=reader.GetString(4), description=reader.GetString(5),
                createdBy=reader.GetGuid(6), submittedBy=reader.IsDBNull(7)?(Guid?)null:reader.GetGuid(7),
                submittedAt=reader.IsDBNull(8)?(DateTimeOffset?)null:reader.GetFieldValue<DateTimeOffset>(8),
                approvedBy=reader.IsDBNull(9)?(Guid?)null:reader.GetGuid(9),
                approvedAt=reader.IsDBNull(10)?(DateTimeOffset?)null:reader.GetFieldValue<DateTimeOffset>(10),
                postedBy=reader.IsDBNull(11)?(Guid?)null:reader.GetGuid(11),
                postedAt=reader.IsDBNull(12)?(DateTimeOffset?)null:reader.GetFieldValue<DateTimeOffset>(12),
                createdAt=reader.GetFieldValue<DateTimeOffset>(13)
            };
        }

        var lines = new List<object>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT l.line_number, l.account_id, a.account_code, a.account_name,
                   l.debit_amount, l.credit_amount, l.description, a.detail_mode,
                   f.id, f.detail_code, f.detail_name,
                   COALESCE((
                       SELECT jsonb_agg(jsonb_build_object('id',d.id,'type',d.dimension_type,
                                                          'code',d.dimension_code,'name',d.dimension_name)
                                        ORDER BY d.dimension_type,d.dimension_code)
                         FROM journal_line_dimensions x
                         JOIN floating_dimensions d
                           ON d.tenant_id=x.tenant_id AND d.company_id=x.company_id AND d.id=x.dimension_id
                        WHERE x.tenant_id=l.tenant_id AND x.company_id=l.company_id AND x.journal_line_id=l.id
                   ), '[]'::jsonb)::text
              FROM journal_lines l
              JOIN accounts a ON a.tenant_id=l.tenant_id AND a.company_id=l.company_id AND a.id=l.account_id
              LEFT JOIN journal_line_fixed_details lf
                ON lf.tenant_id=l.tenant_id AND lf.company_id=l.company_id AND lf.journal_line_id=l.id
              LEFT JOIN fixed_account_details f
                ON f.tenant_id=lf.tenant_id AND f.company_id=lf.company_id AND f.id=lf.fixed_detail_id
             WHERE l.tenant_id=@tenant AND l.company_id=@company AND l.journal_entry_id=@id
             ORDER BY l.line_number
            """, c, tx))
        {
            cmd.Parameters.AddWithValue("tenant", tenant);
            cmd.Parameters.AddWithValue("company", companyId);
            cmd.Parameters.AddWithValue("id", journalId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var floating = JsonDocument.Parse(reader.GetString(11)).RootElement.Clone();
                lines.Add(new {
                    lineNumber=reader.GetInt32(0), accountId=reader.GetGuid(1),
                    accountCode=reader.GetString(2), accountName=reader.GetString(3),
                    debit=reader.GetDecimal(4).ToString(CultureInfo.InvariantCulture), credit=reader.GetDecimal(5).ToString(CultureInfo.InvariantCulture), description=reader.GetString(6),
                    detailMode=reader.GetString(7),
                    fixedDetail=reader.IsDBNull(8) ? null : new { id=reader.GetGuid(8), code=reader.GetString(9), name=reader.GetString(10) },
                    floatingDimensions=floating
                });
            }
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { journal = header, lines });
    }

            private static async Task WriteAudit(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid tenant, Guid company, Guid actor,
        Guid journalId, string eventType, CancellationToken ct)
    {
        await using var audit = new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id)
            VALUES(@tenant,@company,@actor,@event,'JOURNAL_ENTRY',@id)
            """, c, tx);
        audit.Parameters.AddWithValue("tenant", tenant);
        audit.Parameters.AddWithValue("company", company);
        audit.Parameters.AddWithValue("actor", actor);
        audit.Parameters.AddWithValue("event", eventType);
        audit.Parameters.AddWithValue("id", journalId);
        await audit.ExecuteNonQueryAsync(ct);
    }

    private static bool TryIdentity(ClaimsPrincipal principal, out Guid tenant, out Guid actor)
    {
        tenant = Guid.Empty;
        actor = Guid.Empty;
        return Guid.TryParse(principal.FindFirst("tenant_id")?.Value, out tenant) &&
            Guid.TryParse(principal.FindFirst("sub")?.Value ??
                principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out actor);
    }

        private static async Task SetTenant(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid tenant, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)", c, tx);
        cmd.Parameters.AddWithValue("tenant", tenant.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed record CreateJournalDraftRequest(
    string? EntryNumber,
    DateOnly EntryDate,
    Guid FiscalPeriodId,
    string? CurrencyCode,
    string? Description,
    string? IdempotencyKey,
    List<CreateJournalLineRequest>? Lines,
    Guid? BankStatementLineId = null);

public sealed record CreateJournalLineRequest(
    Guid AccountId,
    decimal DebitAmount,
    decimal CreditAmount,
    string? Description,
    Guid? FixedDetailId = null,
    List<Guid>? DimensionIds = null);

public sealed record CreateReversalDraftRequest(
    string? EntryNumber, DateOnly EntryDate, Guid FiscalPeriodId,
    string? IdempotencyKey, string? Description);
