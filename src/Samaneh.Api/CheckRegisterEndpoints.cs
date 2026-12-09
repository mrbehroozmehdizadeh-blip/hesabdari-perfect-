using System.Security.Claims;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

public static class CheckRegisterEndpoints
{
    private static readonly string[] Directions = ["RECEIVED", "ISSUED"];
    private static readonly string[] Statuses = ["RECEIVED", "ISSUED", "DEPOSITED", "CLEARED", "BOUNCED", "PAID", "CANCELLED"];

    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/checks").RequireAuthorization();
        group.MapGet("/", List);
        group.MapPost("/", Create);
        group.MapPatch("/{instrumentId:guid}/status", ChangeStatus);
        group.MapGet("/{instrumentId:guid}/history", History);
    }

    private static async Task<IResult> List(
        Guid companyId, DateOnly? asOf, DateOnly? dueFrom, DateOnly? dueTo,
        string? direction, string? status, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        direction = Normalize(direction);
        status = Normalize(status);
        if (direction is not null && !Directions.Contains(direction))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["direction"] = ["جهت سند معتبر نیست."] });
        if (status is not null && !Statuses.Contains(status))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["وضعیت سند معتبر نیست."] });
        if (dueFrom.HasValue && dueTo.HasValue && dueTo.Value < dueFrom.Value)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["dueTo"] = ["پایان بازه سررسید نمی‌تواند قبل از شروع آن باشد."] });

        var today = asOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "CHECKS_READ", ct))
            return Results.Forbid();

        await using var summaryCmd = new NpgsqlCommand("""
            SELECT
              count(*) FILTER (WHERE status IN ('RECEIVED','ISSUED','DEPOSITED','BOUNCED') AND due_date < @today),
              count(*) FILTER (WHERE status IN ('RECEIVED','ISSUED','DEPOSITED','BOUNCED') AND due_date = @today),
              count(*) FILTER (WHERE status IN ('RECEIVED','ISSUED','DEPOSITED','BOUNCED') AND due_date > @today AND due_date <= @today + 7),
              count(*) FILTER (WHERE status IN ('RECEIVED','ISSUED','DEPOSITED','BOUNCED'))
            FROM financial_instruments
            WHERE tenant_id=@t AND company_id=@c
              AND (@direction IS NULL OR direction=@direction)
              AND (@status IS NULL OR status=@status)
              AND (@from_date IS NULL OR due_date>=@from_date)
              AND (@to_date IS NULL OR due_date<=@to_date)
            """, c, tx);
        AddListParameters(summaryCmd, tenant, companyId, today, dueFrom, dueTo, direction, status);
        await using var sr = await summaryCmd.ExecuteReaderAsync(ct);
        await sr.ReadAsync(ct);
        var summary = new {
            overdue = sr.GetInt64(0),
            dueToday = sr.GetInt64(1),
            dueNextSevenDays = sr.GetInt64(2),
            open = sr.GetInt64(3)
        };
        await sr.CloseAsync();

        await using var cmd = new NpgsqlCommand("""
            SELECT id,instrument_type,direction,instrument_number,counterparty_name,bank_name,bank_account_id,
                   issue_date,due_date,amount,currency_code,status,description,created_at
              FROM financial_instruments
             WHERE tenant_id=@t AND company_id=@c
               AND (@direction IS NULL OR direction=@direction)
               AND (@status IS NULL OR status=@status)
               AND (@from_date IS NULL OR due_date>=@from_date)
               AND (@to_date IS NULL OR due_date<=@to_date)
             ORDER BY CASE WHEN status IN ('RECEIVED','ISSUED','DEPOSITED','BOUNCED') THEN 0 ELSE 1 END,
                      due_date,created_at DESC
             LIMIT 500
            """, c, tx);
        AddListParameters(cmd, tenant, companyId, today, dueFrom, dueTo, direction, status);
        var items = new List<object>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                items.Add(new {
                    id = reader.GetGuid(0), instrumentType = reader.GetString(1), direction = reader.GetString(2),
                    instrumentNumber = reader.GetString(3), counterpartyName = reader.GetString(4),
                    bankName = reader.GetString(5), bankAccountId = reader.IsDBNull(6) ? (Guid?)null : reader.GetGuid(6),
                    issueDate = reader.GetFieldValue<DateOnly>(7), dueDate = reader.GetFieldValue<DateOnly>(8),
                    amount = reader.GetDecimal(9).ToString("0.################", System.Globalization.CultureInfo.InvariantCulture),
                    currencyCode = reader.GetString(10).Trim(), status = reader.GetString(11),
                    description = reader.GetString(12), createdAt = reader.GetFieldValue<DateTimeOffset>(13)
                });
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { asOf = today, summary, items, limit = 500 });
    }

    private static async Task<IResult> Create(
        Guid companyId, CreateFinancialInstrument input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        var direction = Normalize(input.Direction);
        var number = input.InstrumentNumber?.Trim();
        var counterparty = input.CounterpartyName?.Trim();
        var bankName = input.BankName?.Trim() ?? "";
        var currency = Normalize(input.CurrencyCode);
        var description = input.Description?.Trim() ?? "";
        if (direction is null || !Directions.Contains(direction) ||
            string.IsNullOrWhiteSpace(number) || number.Length > 100 ||
            string.IsNullOrWhiteSpace(counterparty) || counterparty.Length > 200 ||
            bankName.Length > 160 || description.Length > 500 ||
            currency is null || currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z') ||
            input.Amount <= 0 || input.Amount > 99999999999999999999.99999999m || decimal.Round(input.Amount, 8) != input.Amount ||\n            input.IssueDate == default || input.DueDate == default || input.DueDate < input.IssueDate)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["instrument"] = ["مشخصات چک، مبلغ، ارز یا تاریخ‌ها معتبر نیستند."] });

        var initialStatus = direction == "RECEIVED" ? "RECEIVED" : "ISSUED";
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "CHECKS_MANAGE", ct))
            return Results.Forbid();

        if (input.BankAccountId.HasValue)
        {
            await using var verify = new NpgsqlCommand("""
                SELECT 1 FROM bank_accounts
                 WHERE tenant_id=@t AND company_id=@c AND id=@bank AND is_active=true AND currency_code=@currency
                """, c, tx);
            verify.Parameters.AddWithValue("t", tenant);
            verify.Parameters.AddWithValue("c", companyId);
            verify.Parameters.AddWithValue("bank", input.BankAccountId.Value);
            verify.Parameters.AddWithValue("currency", currency);
            if (await verify.ExecuteScalarAsync(ct) is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["bankAccountId"] = ["حساب بانکی باید فعال، متعلق به همین شرکت و دارای ارز یکسان باشد."] });
        }

        var id = Guid.NewGuid();
        try
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO financial_instruments
                    (id,tenant_id,company_id,instrument_type,direction,instrument_number,counterparty_name,
                     bank_name,bank_account_id,issue_date,due_date,amount,currency_code,status,description,created_by)
                VALUES (@id,@t,@c,'CHEQUE',@direction,@number,@counterparty,@bank_name,@bank_account,
                        @issue,@due,@amount,@currency,@status,@description,@actor)
                """, c, tx);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("t", tenant);
            insert.Parameters.AddWithValue("c", companyId);
            insert.Parameters.AddWithValue("direction", direction);
            insert.Parameters.AddWithValue("number", number);
            insert.Parameters.AddWithValue("counterparty", counterparty);
            insert.Parameters.AddWithValue("bank_name", bankName);
            insert.Parameters.Add(new NpgsqlParameter("bank_account", NpgsqlDbType.Uuid) { Value = (object?)input.BankAccountId ?? DBNull.Value });
            insert.Parameters.AddWithValue("issue", input.IssueDate);
            insert.Parameters.AddWithValue("due", input.DueDate);
            insert.Parameters.AddWithValue("amount", input.Amount);
            insert.Parameters.AddWithValue("currency", currency);
            insert.Parameters.AddWithValue("status", initialStatus);
            insert.Parameters.AddWithValue("description", description);
            insert.Parameters.AddWithValue("actor", actor);
            await insert.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict(new { error = "شماره چک با همین جهت و حساب بانکی قبلاً در این شرکت ثبت شده است." });
        }

        await using (var history = new NpgsqlCommand("""
            INSERT INTO financial_instrument_status_history
                (tenant_id,company_id,instrument_id,from_status,to_status,changed_by,change_note)
            VALUES (@t,@c,@id,NULL,@status,@actor,'ثبت اولیه')
            """, c, tx))
        {
            history.Parameters.AddWithValue("t", tenant);
            history.Parameters.AddWithValue("c", companyId);
            history.Parameters.AddWithValue("id", id);
            history.Parameters.AddWithValue("status", initialStatus);
            history.Parameters.AddWithValue("actor", actor);
            await history.ExecuteNonQueryAsync(ct);
        }
        await Audit(c, tx, tenant, companyId, actor, "CHECK_CREATED", id,
            new { direction, instrumentNumber = number, counterpartyName = counterparty, amount = input.Amount, currencyCode = currency }, ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/companies/{companyId}/checks/{id}", new { id, status = initialStatus, direction, instrumentNumber = number });
    }

    private static async Task<IResult> ChangeStatus(
        Guid companyId, Guid instrumentId, ChangeFinancialInstrumentStatus input,
        ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        var next = Normalize(input.Status);
        var note = input.Note?.Trim() ?? "";
        if (next is null || !Statuses.Contains(next) || note.Length > 500)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["وضعیت یا توضیحات معتبر نیست."] });

        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "CHECKS_MANAGE", ct))
            return Results.Forbid();

        string direction;
        string current;
        await using (var check = new NpgsqlCommand("""
            SELECT direction,status FROM financial_instruments
             WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE
            """, c, tx))
        {
            check.Parameters.AddWithValue("t", tenant);
            check.Parameters.AddWithValue("c", companyId);
            check.Parameters.AddWithValue("id", instrumentId);
            await using var reader = await check.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            direction = reader.GetString(0);
            current = reader.GetString(1);
        }

        if (!CanTransition(direction, current, next))
            return Results.Conflict(new { error = "تغییر وضعیت در این مرحله از چرخه چک مجاز نیست.", currentStatus = current, requestedStatus = next });

        await using (var update = new NpgsqlCommand("""
            UPDATE financial_instruments SET status=@next,updated_at=now()
             WHERE tenant_id=@t AND company_id=@c AND id=@id
            """, c, tx))
        {
            update.Parameters.AddWithValue("next", next);
            update.Parameters.AddWithValue("t", tenant);
            update.Parameters.AddWithValue("c", companyId);
            update.Parameters.AddWithValue("id", instrumentId);
            await update.ExecuteNonQueryAsync(ct);
        }
        await using (var history = new NpgsqlCommand("""
            INSERT INTO financial_instrument_status_history
                (tenant_id,company_id,instrument_id,from_status,to_status,changed_by,change_note)
            VALUES (@t,@c,@id,@previous,@next,@actor,@note)
            """, c, tx))
        {
            history.Parameters.AddWithValue("t", tenant);
            history.Parameters.AddWithValue("c", companyId);
            history.Parameters.AddWithValue("id", instrumentId);
            history.Parameters.AddWithValue("previous", current);
            history.Parameters.AddWithValue("next", next);
            history.Parameters.AddWithValue("actor", actor);
            history.Parameters.AddWithValue("note", note);
            await history.ExecuteNonQueryAsync(ct);
        }
        await Audit(c, tx, tenant, companyId, actor, "CHECK_STATUS_CHANGED", instrumentId,
            new { fromStatus = current, toStatus = next, note }, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { id = instrumentId, previousStatus = current, status = next });
    }

    private static async Task<IResult> History(
        Guid companyId, Guid instrumentId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "CHECKS_READ", ct))
            return Results.Forbid();
        await using var cmd = new NpgsqlCommand("""
            SELECT h.id,h.from_status,h.to_status,h.change_note,h.changed_at,h.changed_by
              FROM financial_instrument_status_history h
              JOIN financial_instruments i
                ON i.tenant_id=h.tenant_id AND i.company_id=h.company_id AND i.id=h.instrument_id
             WHERE h.tenant_id=@t AND h.company_id=@c AND h.instrument_id=@id
             ORDER BY h.changed_at,h.id
            """, c, tx);
        cmd.Parameters.AddWithValue("t", tenant);
        cmd.Parameters.AddWithValue("c", companyId);
        cmd.Parameters.AddWithValue("id", instrumentId);
        var rows = new List<object>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                rows.Add(new {
                    id = reader.GetGuid(0), fromStatus = reader.IsDBNull(1) ? null : reader.GetString(1),
                    toStatus = reader.GetString(2), note = reader.GetString(3),
                    changedAt = reader.GetFieldValue<DateTimeOffset>(4), changedBy = reader.GetGuid(5)
                });
        }
        if (rows.Count == 0) return Results.NotFound();
        await tx.CommitAsync(ct);
        return Results.Ok(rows);
    }

    private static bool CanTransition(string direction, string current, string next)
    {
        if (direction == "RECEIVED")
            return current switch {
                "RECEIVED" => next is "DEPOSITED" or "BOUNCED" or "CANCELLED",
                "DEPOSITED" => next is "CLEARED" or "BOUNCED" or "CANCELLED",
                "BOUNCED" => next is "DEPOSITED" or "CANCELLED",
                _ => false
            };
        return current switch {
            "ISSUED" => next is "PAID" or "BOUNCED" or "CANCELLED",
            "BOUNCED" => next is "ISSUED" or "CANCELLED",
            _ => false
        };
    }

    private static void AddListParameters(NpgsqlCommand cmd, Guid tenant, Guid company, DateOnly today,
        DateOnly? from, DateOnly? to, string? direction, string? status)
    {
        cmd.Parameters.AddWithValue("t", tenant);
        cmd.Parameters.AddWithValue("c", company);
        cmd.Parameters.Add(new NpgsqlParameter("today", NpgsqlDbType.Date) { Value = today });
        cmd.Parameters.Add(new NpgsqlParameter("from_date", NpgsqlDbType.Date) { Value = (object?)from ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("to_date", NpgsqlDbType.Date) { Value = (object?)to ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("direction", NpgsqlDbType.Varchar) { Value = (object?)direction ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = (object?)status ?? DBNull.Value });
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
    private static bool Identity(ClaimsPrincipal p, out Guid tenant, out Guid actor)
    {
        tenant = Guid.Empty; actor = Guid.Empty;
        return Guid.TryParse(p.FindFirst("tenant_id")?.Value, out tenant) &&
               Guid.TryParse(p.FindFirst("sub")?.Value ?? p.FindFirst(ClaimTypes.NameIdentifier)?.Value, out actor);
    }
    private static async Task SetTenant(NpgsqlConnection c, NpgsqlTransaction tx, Guid tenant, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)", c, tx);
        cmd.Parameters.AddWithValue("tenant", tenant.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }
    private static async Task Audit(NpgsqlConnection c, NpgsqlTransaction tx, Guid tenant, Guid company,
        Guid actor, string type, Guid id, object payload, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
            VALUES(@t,@c,@actor,@type,'FINANCIAL_INSTRUMENT',@id,@payload::jsonb)
            """, c, tx);
        cmd.Parameters.AddWithValue("t", tenant);
        cmd.Parameters.AddWithValue("c", company);
        cmd.Parameters.AddWithValue("actor", actor);
        cmd.Parameters.AddWithValue("type", type);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("payload", JsonSerializer.Serialize(payload));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed record CreateFinancialInstrument(
    string? Direction, string? InstrumentNumber, string? CounterpartyName, string? BankName,
    Guid? BankAccountId, DateOnly IssueDate, DateOnly DueDate, decimal Amount,
    string? CurrencyCode, string? Description);
public sealed record ChangeFinancialInstrumentStatus(string? Status, string? Note);
