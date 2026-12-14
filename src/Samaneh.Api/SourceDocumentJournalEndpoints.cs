using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

public static class SourceDocumentJournalEndpoints
{
    public static void Map(WebApplication app)
    {
        var invoices = app.MapGroup("/api/companies/{companyId:guid}/invoices").RequireAuthorization();
        invoices.MapPost("/{invoiceId:guid}/accounting-draft", InvoiceDraft);
        invoices.MapPost("/{invoiceId:guid}/settlements/{settlementId:guid}/accounting-draft", SettlementDraft);

        var treasury = app.MapGroup("/api/companies/{companyId:guid}/treasury/instruments").RequireAuthorization();
        treasury.MapPost("/{instrumentId:guid}/accounting-draft", TreasuryDraft);
    }

    private static async Task<IResult> InvoiceDraft(Guid companyId, Guid invoiceId, InvoiceDraftRequest input,
        ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "INVOICES_MANAGE", ct) ||
            !await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_CREATE", ct))
            return Results.Forbid();

        string type, currency;
        DateOnly invoiceDate;
        decimal net, tax, total;
        await using (var cmd = new NpgsqlCommand("""
            SELECT invoice_type,currency_code,invoice_date,subtotal-discount_total,tax_total,grand_total
              FROM invoice_documents
             WHERE tenant_id=@t AND company_id=@c AND id=@id
            """, c, tx))
        {
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId); cmd.Parameters.AddWithValue("id", invoiceId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound();
            type = r.GetString(0); currency = r.GetString(1).Trim(); invoiceDate = r.GetFieldValue<DateOnly>(2);
            net = r.GetDecimal(3); tax = r.GetDecimal(4); total = r.GetDecimal(5);
        }

        var lines = new List<SourceLine>();
        if (type == "SALE")
        {
            lines.Add(new(input.CounterpartyAccountId, total, 0m, "حساب دریافتنی فاکتور فروش"));
            if (net > 0) lines.Add(new(input.OperatingAccountId, 0m, net, "درآمد خالص فروش"));
            if (tax > 0) lines.Add(new(input.TaxAccountId ?? Guid.Empty, 0m, tax, "مالیات و عوارض فروش"));
        }
        else
        {
            if (net > 0) lines.Add(new(input.OperatingAccountId, net, 0m, "خرید یا هزینه خالص"));
            if (tax > 0) lines.Add(new(input.TaxAccountId ?? Guid.Empty, tax, 0m, "مالیات ارزش افزوده خرید"));
            lines.Add(new(input.CounterpartyAccountId, 0m, total, "حساب پرداختنی فاکتور خرید"));
        }
        if (lines.Any(x => x.AccountId == Guid.Empty))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["taxAccountId"] = ["برای فاکتور دارای مالیات، حساب مالیاتی الزامی است."] });

        var expected = type == "SALE"
            ? new Dictionary<Guid,string> { [input.CounterpartyAccountId] = "ASSET", [input.OperatingAccountId] = "REVENUE" }
            : new Dictionary<Guid,string> { [input.CounterpartyAccountId] = "LIABILITY", [input.OperatingAccountId] = "EXPENSE" };
        if (tax > 0) expected[input.TaxAccountId!.Value] = type == "SALE" ? "LIABILITY" : "ASSET";
        var result = await CreateSourceDraft(c, tx, tenant, companyId, actor, input.FiscalPeriodId,
            input.EntryNumber, input.EntryDate ?? invoiceDate, currency, $"سند حسابداری فاکتور {type} #{invoiceId}",
            "INVOICE", invoiceId, null, null, lines, expected, ct);
        if (result is not null) return result;
        await tx.CommitAsync(ct);
        return Results.Ok(new { sourceType = "INVOICE", sourceId = invoiceId, status = "DRAFT" });
    }

    private static async Task<IResult> SettlementDraft(Guid companyId, Guid invoiceId, Guid settlementId,
        SettlementDraftRequest input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "INVOICE_SETTLEMENTS_MANAGE", ct) ||
            !await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_CREATE", ct))
            return Results.Forbid();

        string type, currency;
        DateOnly date;
        decimal amount;
        await using (var cmd = new NpgsqlCommand("""
            SELECT i.invoice_type,i.currency_code,s.settlement_date,s.amount
              FROM invoice_settlements s JOIN invoice_documents i
                ON i.tenant_id=s.tenant_id AND i.company_id=s.company_id AND i.id=s.invoice_id
             WHERE s.tenant_id=@t AND s.company_id=@c AND s.invoice_id=@invoice AND s.id=@settlement
            """, c, tx))
        {
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            cmd.Parameters.AddWithValue("invoice", invoiceId); cmd.Parameters.AddWithValue("settlement", settlementId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound();
            type = r.GetString(0); currency = r.GetString(1).Trim(); date = r.GetFieldValue<DateOnly>(2); amount = r.GetDecimal(3);
        }

        var lines = type == "SALE"
            ? new List<SourceLine> { new(input.CashOrBankAccountId, amount, 0m, "وجه نقد یا بانک بابت دریافت مشتری"), new(input.CounterpartyAccountId, 0m, amount, "کاهش حساب دریافتنی مشتری") }
            : new List<SourceLine> { new(input.CounterpartyAccountId, amount, 0m, "کاهش حساب پرداختنی تأمین‌کننده"), new(input.CashOrBankAccountId, 0m, amount, "وجه نقد یا بانک بابت پرداخت") };
        var expected = type == "SALE"
            ? new Dictionary<Guid,string> { [input.CashOrBankAccountId] = "ASSET", [input.CounterpartyAccountId] = "ASSET" }
            : new Dictionary<Guid,string> { [input.CashOrBankAccountId] = "ASSET", [input.CounterpartyAccountId] = "LIABILITY" };
        var result = await CreateSourceDraft(c, tx, tenant, companyId, actor, input.FiscalPeriodId,
            input.EntryNumber, input.EntryDate ?? date, currency, $"سند حسابداری تسویه فاکتور #{invoiceId}",
            "INVOICE_SETTLEMENT", settlementId, null, null, lines, expected, ct);
        if (result is not null) return result;
        await tx.CommitAsync(ct);
        return Results.Ok(new { sourceType = "INVOICE_SETTLEMENT", sourceId = settlementId, status = "DRAFT" });
    }

    private static async Task<IResult> TreasuryDraft(Guid companyId, Guid instrumentId, TreasuryDraftRequest input,
        ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "TREASURY_MANAGE", ct) ||
            !await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "JOURNALS_CREATE", ct))
            return Results.Forbid();

        string type, status, currency;
        DateOnly issueDate;
        decimal amount;
        await using (var cmd = new NpgsqlCommand("""
            SELECT instrument_type,instrument_status,currency_code,issue_date,amount
              FROM treasury_instruments
             WHERE tenant_id=@t AND company_id=@c AND id=@id
            """, c, tx))
        {
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId); cmd.Parameters.AddWithValue("id", instrumentId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound();
            type = r.GetString(0); status = r.GetString(1); currency = r.GetString(2).Trim();
            issueDate = r.GetFieldValue<DateOnly>(3); amount = r.GetDecimal(4);
        }
        if ((type == "RECEIVED" && status is not ("RECEIVED" or "DEPOSITED")) ||
            (type == "PAYABLE" && status != "ISSUED"))
            return Results.Conflict(new { error = "برای سند وصول‌شده، پرداخت‌شده، برگشتی یا لغوشده پیش‌نویس اولیه ایجاد نمی‌شود." });

        var lines = type == "RECEIVED"
            ? new List<SourceLine> { new(input.InstrumentAccountId, amount, 0m, "اسناد دریافتنی"), new(input.CounterpartyAccountId, 0m, amount, "کاهش حساب دریافتنی طرف حساب") }
            : new List<SourceLine> { new(input.CounterpartyAccountId, amount, 0m, "کاهش حساب پرداختنی طرف حساب"), new(input.InstrumentAccountId, 0m, amount, "اسناد پرداختنی") };
        var expected = type == "RECEIVED"
            ? new Dictionary<Guid,string> { [input.InstrumentAccountId] = "ASSET", [input.CounterpartyAccountId] = "ASSET" }
            : new Dictionary<Guid,string> { [input.InstrumentAccountId] = "LIABILITY", [input.CounterpartyAccountId] = "LIABILITY" };
        var result = await CreateSourceDraft(c, tx, tenant, companyId, actor, input.FiscalPeriodId,
            input.EntryNumber, input.EntryDate ?? issueDate, currency, $"سند حسابداری چک {type} #{instrumentId}",
            "TREASURY_INSTRUMENT", instrumentId, null, null, lines, expected, ct);
        if (result is not null) return result;
        await tx.CommitAsync(ct);
        return Results.Ok(new { sourceType = "TREASURY_INSTRUMENT", sourceId = instrumentId, status = "DRAFT" });
    }

    private static async Task<IResult?> CreateSourceDraft(NpgsqlConnection c, NpgsqlTransaction tx, Guid tenant,
        Guid company, Guid actor, Guid periodId, string? entryNumber, DateOnly entryDate, string currency,
        string description, string sourceType, Guid sourceId, Guid? unused1, Guid? unused2,
        List<SourceLine> lines, Dictionary<Guid,string> expectedClasses, CancellationToken ct)
    {
        var number = entryNumber?.Trim();
        if (string.IsNullOrWhiteSpace(number) || number.Length > 50 || periodId == Guid.Empty ||
            lines.Count < 2 || lines.Select(x => x.AccountId).Distinct().Count() != lines.Count ||
            lines.Any(x => x.AccountId == Guid.Empty || x.Debit < 0 || x.Credit < 0 ||
                (x.Debit == 0 && x.Credit == 0) || (x.Debit > 0 && x.Credit > 0)) ||
            lines.Sum(x => x.Debit) <= 0 || lines.Sum(x => x.Debit) != lines.Sum(x => x.Credit))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["journal"] = ["شماره سند، دوره مالی و سطرهای متوازن معتبر الزامی است."] });

        await using (var period = new NpgsqlCommand("""
            SELECT p.period_status,p.starts_on,p.ends_on,co.functional_currency
              FROM fiscal_periods p JOIN companies co ON co.tenant_id=p.tenant_id AND co.id=p.company_id
             WHERE p.tenant_id=@t AND p.company_id=@c AND p.id=@period
            """, c, tx))
        {
            period.Parameters.AddWithValue("t", tenant); period.Parameters.AddWithValue("c", company); period.Parameters.AddWithValue("period", periodId);
            await using var r = await period.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["fiscalPeriodId"] = ["دوره مالی متعلق به این شرکت نیست."] });
            if (r.GetString(0) != "OPEN" || entryDate < r.GetFieldValue<DateOnly>(1) || entryDate > r.GetFieldValue<DateOnly>(2))
                return Results.Conflict(new { error = "دوره مالی باز نیست یا تاریخ سند خارج از محدوده آن است." });
            if (!string.Equals(r.GetString(3).Trim(), currency, StringComparison.Ordinal))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["currencyCode"] = ["ارز سند باید با ارز عملیاتی شرکت یکسان باشد."] });
        }

        var ids = expectedClasses.Keys.ToArray();
        if (ids.Length != expectedClasses.Count || ids.Any(id => id == Guid.Empty))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["حساب‌های متناظر معتبر نیستند."] });
        await using (var accounts = new NpgsqlCommand("""
            SELECT id,account_class,detail_mode FROM accounts
             WHERE tenant_id=@t AND company_id=@c AND id=ANY(@ids) AND is_active AND is_postable
            """, c, tx))
        {
            accounts.Parameters.AddWithValue("t", tenant); accounts.Parameters.AddWithValue("c", company); accounts.Parameters.AddWithValue("ids", ids);
            var found = new Dictionary<Guid,(string Class,string Detail)>();
            await using var r = await accounts.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) found[r.GetGuid(0)] = (r.GetString(1),r.GetString(2));
            if (found.Count != ids.Length || expectedClasses.Any(x => !found.TryGetValue(x.Key,out var a) || a.Class != x.Value || a.Detail != "NONE"))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["حساب‌ها باید فعال، قابل ثبت، دارای طبقه صحیح و بدون تفصیلی اجباری باشند."] });
        }

        var sourceKey = $"source:{sourceType.ToLowerInvariant()}:{sourceId:N}";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{sourceKey}|{number}|{entryDate:yyyy-MM-dd}|{periodId:N}|{currency}|{string.Join(";",lines.Select(x=>$"{x.AccountId:N}:{x.Debit.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{x.Credit.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))}"))).ToLowerInvariant();
        await using (var existing = new NpgsqlCommand("""
            SELECT id,request_fingerprint,entry_status FROM journal_entries
             WHERE tenant_id=@t AND company_id=@c AND idempotency_key=@key
            """, c, tx))
        {
            existing.Parameters.AddWithValue("t", tenant); existing.Parameters.AddWithValue("c", company); existing.Parameters.AddWithValue("key", sourceKey);
            await using var r = await existing.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var id = r.GetGuid(0); var old = r.IsDBNull(1) ? "" : r.GetString(1).Trim(); var status = r.GetString(2);
                if (old != fingerprint) return Results.Conflict(new { error = "برای این سند منبع پیش‌نویس دیگری با اطلاعات متفاوت وجود دارد." });
                return Results.Ok(new { id, status, reused = true });
            }
        }

        var journalId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO journal_entries(id,tenant_id,company_id,fiscal_period_id,entry_number,entry_date,currency_code,
              entry_status,description,idempotency_key,request_fingerprint,created_by,
              source_invoice_id,source_invoice_settlement_id,source_treasury_instrument_id)
            VALUES(@id,@t,@c,@period,@number,@date,@currency,'DRAFT',@description,@key,@fingerprint,@actor,
              @invoice,@settlement,@instrument)
            """, c, tx))
        {
            insert.Parameters.AddWithValue("id",journalId); insert.Parameters.AddWithValue("t",tenant); insert.Parameters.AddWithValue("c",company);
            insert.Parameters.AddWithValue("period",periodId); insert.Parameters.AddWithValue("number",number!);
            insert.Parameters.AddWithValue("date",entryDate); insert.Parameters.AddWithValue("currency",currency);
            insert.Parameters.AddWithValue("description",description); insert.Parameters.AddWithValue("key",sourceKey);
            insert.Parameters.AddWithValue("fingerprint",fingerprint); insert.Parameters.AddWithValue("actor",actor);
            insert.Parameters.AddWithValue("invoice",sourceType=="INVOICE"?(object)sourceId:DBNull.Value);
            insert.Parameters.AddWithValue("settlement",sourceType=="INVOICE_SETTLEMENT"?(object)sourceId:DBNull.Value);
            insert.Parameters.AddWithValue("instrument",sourceType=="TREASURY_INSTRUMENT"?(object)sourceId:DBNull.Value);
            try { await insert.ExecuteNonQueryAsync(ct); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            { return Results.Conflict(new { error = "برای سند منبع یا شماره سند قبلاً پیش‌نویس ثبت شده است." }); }
        }

        for (var i=0;i<lines.Count;i++)
        {
            var line=lines[i];
            await using var insertLine=new NpgsqlCommand("""
                INSERT INTO journal_lines(tenant_id,company_id,journal_entry_id,line_number,account_id,debit_amount,credit_amount,description)
                VALUES(@t,@c,@j,@n,@account,@debit,@credit,@description)
                """,c,tx);
            insertLine.Parameters.AddWithValue("t",tenant); insertLine.Parameters.AddWithValue("c",company);
            insertLine.Parameters.AddWithValue("j",journalId); insertLine.Parameters.AddWithValue("n",i+1);
            insertLine.Parameters.AddWithValue("account",line.AccountId); insertLine.Parameters.AddWithValue("debit",line.Debit);
            insertLine.Parameters.AddWithValue("credit",line.Credit); insertLine.Parameters.AddWithValue("description",line.Description);
            await insertLine.ExecuteNonQueryAsync(ct);
        }
        await using (var audit=new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
            VALUES(@t,@c,@a,'SOURCE_DOCUMENT_JOURNAL_DRAFT_CREATED','JOURNAL_ENTRY',@id,
              jsonb_build_object('sourceType',@sourceType,'sourceId',@sourceId,'entryNumber',@number))
            """,c,tx))
        {
            audit.Parameters.AddWithValue("t",tenant); audit.Parameters.AddWithValue("c",company); audit.Parameters.AddWithValue("a",actor);
            audit.Parameters.AddWithValue("id",journalId); audit.Parameters.AddWithValue("sourceType",sourceType);
            audit.Parameters.AddWithValue("sourceId",sourceId); audit.Parameters.AddWithValue("number",number!);
            await audit.ExecuteNonQueryAsync(ct);
        }
        return null;
    }

    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor)
    {
        tenant=Guid.Empty; actor=Guid.Empty;
        return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant) &&
            Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);
    }
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);
        cmd.Parameters.AddWithValue("tenant",tenant.ToString()); await cmd.ExecuteNonQueryAsync(ct);
    }
    private sealed record SourceLine(Guid AccountId,decimal Debit,decimal Credit,string Description);
}
public sealed record InvoiceDraftRequest(Guid FiscalPeriodId,string? EntryNumber,DateOnly? EntryDate,Guid CounterpartyAccountId,Guid OperatingAccountId,Guid? TaxAccountId);
public sealed record SettlementDraftRequest(Guid FiscalPeriodId,string? EntryNumber,DateOnly? EntryDate,Guid CounterpartyAccountId,Guid CashOrBankAccountId);
public sealed record TreasuryDraftRequest(Guid FiscalPeriodId,string? EntryNumber,DateOnly? EntryDate,Guid CounterpartyAccountId,Guid InstrumentAccountId);
