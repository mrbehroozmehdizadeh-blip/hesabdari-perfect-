using System.Globalization;
using System.Security.Claims;
using Npgsql;

public static class ExchangeRateEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/fx").RequireAuthorization();

        group.MapGet("/currencies", async Task<IResult> (Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "FX_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT currency_code,currency_name,minor_units,is_functional,is_active
                  FROM company_currencies
                 WHERE tenant_id=@t AND company_id=@c
                 ORDER BY is_functional DESC,currency_code
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            var rows = new List<object>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    rows.Add(new { currencyCode = r.GetString(0), name = r.GetString(1), minorUnits = r.GetInt16(2), isFunctional = r.GetBoolean(3), isActive = r.GetBoolean(4) });
            await tx.CommitAsync(ct);
            return Results.Ok(rows);
        });

        group.MapPost("/currencies", async Task<IResult> (Guid companyId, AddCompanyCurrency input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var code = input.CurrencyCode?.Trim().ToUpperInvariant();
            var name = input.Name?.Trim() ?? "";
            if (code is null || code.Length != 3 || !code.All(char.IsAsciiLetter) || name.Length > 100 || input.MinorUnits is < 0 or > 4)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["currency"] = ["کد سه‌حرفی ارز و تعداد اعشار بین صفر تا چهار معتبر باشد."] });
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "FX_MANAGE", ct)) return Results.Forbid();
            // The functional currency is seeded from companies and cannot be changed through this endpoint.
            await using (var company = new NpgsqlCommand("SELECT functional_currency FROM companies WHERE tenant_id=@t AND id=@c FOR KEY SHARE", c, tx))
            {
                company.Parameters.AddWithValue("t", tenant); company.Parameters.AddWithValue("c", companyId);
                var functional = (await company.ExecuteScalarAsync(ct) as string)?.Trim();
                if (functional is null) return Results.NotFound();
                if (functional.Equals(code, StringComparison.Ordinal)) return Results.Conflict(new { error = "ارز عملیاتی از اطلاعات شرکت تأمین می‌شود و از این مسیر قابل ثبت مجدد نیست." });
            }
            try
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO company_currencies(tenant_id,company_id,currency_code,currency_name,minor_units,is_functional,is_active,created_by)
                    VALUES(@t,@c,@code,@name,@minor,false,true,@actor)
                    """, c, tx);
                cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
                cmd.Parameters.AddWithValue("code", code); cmd.Parameters.AddWithValue("name", name);
                cmd.Parameters.AddWithValue("minor", input.MinorUnits); cmd.Parameters.AddWithValue("actor", actor);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            { return Results.Conflict(new { error = "این ارز قبلاً برای شرکت ثبت شده است." }); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation || ex.SqlState == PostgresErrorCodes.CheckViolation || ex.SqlState == PostgresErrorCodes.RaiseException)
            { return Results.ValidationProblem(new Dictionary<string, string[]> { ["currency"] = ["ارز با قواعد شرکت سازگار نیست."] }); }
            await Audit(c, tx, tenant, companyId, actor, "COMPANY_CURRENCY_CREATED", "COMPANY_CURRENCY", Guid.Empty, new { currencyCode = code, name, input.MinorUnits }, ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/companies/{companyId}/fx/currencies/{code}", new { currencyCode = code, name, minorUnits = input.MinorUnits, isFunctional = false, isActive = true });
        });

        group.MapGet("/quotes", async Task<IResult> (Guid companyId, string? baseCurrency, string? quoteCurrency, string? rateType, DateTimeOffset? effectiveFrom, DateTimeOffset? effectiveTo, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var baseCode = Normalize(baseCurrency); var quoteCode = Normalize(quoteCurrency); var kind = Normalize(rateType);
            if ((baseCode is not null && baseCode.Length != 3) || (quoteCode is not null && quoteCode.Length != 3) ||
                (kind is not null && !new[] { "SPOT", "CLOSING", "CONTRACTUAL", "AVERAGE" }.Contains(kind)) ||
                (effectiveFrom is not null && effectiveTo is not null && effectiveTo < effectiveFrom))
                return Results.BadRequest(new { error = "فیلترهای نرخ ارز معتبر نیستند." });
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "FX_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT id,base_currency,quote_currency,rate_type,exchange_rate::text,effective_at,source_name,source_reference,created_at
                  FROM exchange_rate_quotes
                 WHERE tenant_id=@t AND company_id=@c
                   AND (@base IS NULL OR base_currency=@base) AND (@quote IS NULL OR quote_currency=@quote)
                   AND (@kind IS NULL OR rate_type=@kind)
                   AND (@from IS NULL OR effective_at>=@from) AND (@to IS NULL OR effective_at<=@to)
                 ORDER BY effective_at DESC,created_at DESC LIMIT 500
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            cmd.Parameters.AddWithValue("base", (object?)baseCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("quote", (object?)quoteCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("kind", (object?)kind ?? DBNull.Value);
            cmd.Parameters.AddWithValue("from", (object?)effectiveFrom ?? DBNull.Value);
            cmd.Parameters.AddWithValue("to", (object?)effectiveTo ?? DBNull.Value);
            var rows = new List<object>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    rows.Add(new { id = r.GetGuid(0), baseCurrency = r.GetString(1), quoteCurrency = r.GetString(2), rateType = r.GetString(3),
                        exchangeRate = r.GetString(4), effectiveAt = r.GetFieldValue<DateTimeOffset>(5), source = r.GetString(6),
                        sourceReference = r.GetString(7), createdAt = r.GetFieldValue<DateTimeOffset>(8) });
            await tx.CommitAsync(ct);
            return Results.Ok(rows);
        });

        group.MapPost("/quotes", async Task<IResult> (Guid companyId, CreateExchangeRateQuote input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var baseCode = Normalize(input.BaseCurrency); var quoteCode = Normalize(input.QuoteCurrency);
            var kind = Normalize(input.RateType); var source = input.SourceName?.Trim(); var reference = input.SourceReference?.Trim() ?? "";
            if (baseCode is null || quoteCode is null || baseCode.Length != 3 || quoteCode.Length != 3 || baseCode == quoteCode ||
                kind is null || !new[] { "SPOT", "CLOSING", "CONTRACTUAL", "AVERAGE" }.Contains(kind) ||
                input.ExchangeRate <= 0 || string.IsNullOrWhiteSpace(source) || source.Length > 120 || reference.Length > 160)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["quote"] = ["جفت ارز، نوع نرخ، مبلغ مثبت و منبع معتبر الزامی است."] });
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "FX_MANAGE", ct)) return Results.Forbid();
            var id = Guid.NewGuid();
            try
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO exchange_rate_quotes(id,tenant_id,company_id,base_currency,quote_currency,rate_type,exchange_rate,effective_at,source_name,source_reference,created_by)
                    VALUES(@id,@t,@c,@base,@quote,@kind,@rate,@effective,@source,@reference,@actor)
                    """, c, tx);
                cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
                cmd.Parameters.AddWithValue("base", baseCode); cmd.Parameters.AddWithValue("quote", quoteCode); cmd.Parameters.AddWithValue("kind", kind);
                cmd.Parameters.AddWithValue("rate", input.ExchangeRate); cmd.Parameters.AddWithValue("effective", input.EffectiveAt);
                cmd.Parameters.AddWithValue("source", source!); cmd.Parameters.AddWithValue("reference", reference); cmd.Parameters.AddWithValue("actor", actor);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            { return Results.Conflict(new { error = "نرخ با همین جفت ارز، نوع، زمان و منبع قبلاً ثبت شده است؛ نرخ قبلی تغییرناپذیر است." }); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation || ex.SqlState == PostgresErrorCodes.CheckViolation || ex.SqlState == PostgresErrorCodes.RaiseException)
            { return Results.ValidationProblem(new Dictionary<string, string[]> { ["quote"] = ["هر دو ارز باید در همین شرکت فعال باشند و نرخ با قواعد پایگاه داده سازگار باشد."] }); }
            await Audit(c, tx, tenant, companyId, actor, "FX_RATE_QUOTE_CREATED", "EXCHANGE_RATE_QUOTE", id,
                new { baseCurrency = baseCode, quoteCurrency = quoteCode, kind, exchangeRate = input.ExchangeRate.ToString(CultureInfo.InvariantCulture), input.EffectiveAt, source, reference }, ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/companies/{companyId}/fx/quotes/{id}", new { id, baseCurrency = baseCode, quoteCurrency = quoteCode, rateType = kind, exchangeRate = input.ExchangeRate, effectiveAt = input.EffectiveAt, source, sourceReference = reference });
        });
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
        cmd.Parameters.AddWithValue("tenant", tenant.ToString()); await cmd.ExecuteNonQueryAsync(ct);
    }
    private static async Task Audit(NpgsqlConnection c, NpgsqlTransaction tx, Guid tenant, Guid company, Guid actor, string type, string entity, Guid id, object payload, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
            VALUES(@t,@c,@actor,@type,@entity,@id,@payload::jsonb)
            """, c, tx);
        cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", company); cmd.Parameters.AddWithValue("actor", actor);
        cmd.Parameters.AddWithValue("type", type); cmd.Parameters.AddWithValue("entity", entity); cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("payload", System.Text.Json.JsonSerializer.Serialize(payload)); await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed record AddCompanyCurrency(string? CurrencyCode, string? Name, short MinorUnits = 2);
public sealed record CreateExchangeRateQuote(string? BaseCurrency, string? QuoteCurrency, string? RateType, decimal ExchangeRate,
    DateTimeOffset EffectiveAt, string? SourceName, string? SourceReference);
