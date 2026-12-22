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
        invoices.MapGet("/{invoiceId:guid}/settlements", SettlementList);
        invoices.MapPost("/{invoiceId:guid}/settlements/{settlementId:guid}/accounting-draft", SettlementDraft);

        var inventory = app.MapGroup("/api/companies/{companyId:guid}/inventory/documents").RequireAuthorization();
        inventory.MapPost("/{documentId:guid}/accounting-draft", InventoryDraft);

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
            lines.Add(new(input.CounterpartyAccountId, total, 0m, "حساب دریافتنی فاکتور فروش", input.CounterpartyFixedDetailId, input.CounterpartyDimensionIds));
            if (net > 0) lines.Add(new(input.OperatingAccountId ?? Guid.Empty, 0m, net, "درآمد خالص فروش", input.OperatingFixedDetailId, input.OperatingDimensionIds));
            if (tax > 0) lines.Add(new(input.TaxAccountId ?? Guid.Empty, 0m, tax, "مالیات و عوارض فروش", input.TaxFixedDetailId, input.TaxDimensionIds));
        }
        else
        {
            if (net > 0) lines.Add(new(input.OperatingAccountId ?? Guid.Empty, net, 0m, "خرید یا هزینه خالص", input.OperatingFixedDetailId, input.OperatingDimensionIds));
            if (tax > 0) lines.Add(new(input.TaxAccountId ?? Guid.Empty, tax, 0m, "مالیات ارزش افزوده خرید", input.TaxFixedDetailId, input.TaxDimensionIds));
            lines.Add(new(input.CounterpartyAccountId, 0m, total, "حساب پرداختنی فاکتور خرید", input.CounterpartyFixedDetailId, input.CounterpartyDimensionIds));
        }
        if (lines.Any(x => x.AccountId == Guid.Empty))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["taxAccountId"] = ["برای فاکتور دارای مالیات، حساب مالیاتی الزامی است."] });

        if (lines.Select(x => x.AccountId).Distinct().Count() != lines.Count)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["برای هر نقش حسابداری باید حساب مستقل انتخاب شود."] });
        var expected = new Dictionary<Guid,string>
        {
            [input.CounterpartyAccountId] = type == "SALE" ? "ASSET" : "LIABILITY"
        };
        if (net > 0) expected[input.OperatingAccountId ?? Guid.Empty] = type == "SALE" ? "REVENUE" : "EXPENSE";
        if (tax > 0) expected[input.TaxAccountId!.Value] = type == "SALE" ? "LIABILITY" : "ASSET";
        var result = await CreateSourceDraft(c, tx, tenant, companyId, actor, input.FiscalPeriodId,
            input.EntryNumber, input.EntryDate ?? invoiceDate, currency, $"سند حسابداری فاکتور {type} #{invoiceId}",
            "INVOICE", invoiceId, null, null, lines, expected, ct);
        if (result is not null) return result;
        await tx.CommitAsync(ct);
        return Results.Ok(new { sourceType = "INVOICE", sourceId = invoiceId, status = "DRAFT" });
    }

    private static async Task<IResult> SettlementList(Guid companyId,Guid invoiceId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
    {
        if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
        await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
        if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct))return Results.Forbid();
        await using var cmd=new NpgsqlCommand("""
            SELECT s.id,s.settlement_date,s.amount::text,s.reference,s.description,
                   j.id,j.entry_status,r.created_at,r.reason
              FROM invoice_settlements s
              LEFT JOIN journal_entries j ON j.tenant_id=s.tenant_id AND j.company_id=s.company_id
                   AND j.source_invoice_settlement_id=s.id
              LEFT JOIN treasury_instrument_invoice_allocations a
                ON a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
              LEFT JOIN treasury_instrument_invoice_allocation_reversals r
                ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
             WHERE s.tenant_id=@t AND s.company_id=@c AND s.invoice_id=@invoice
             ORDER BY s.settlement_date DESC,s.created_at DESC
            """,c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("invoice",invoiceId);
        var rows=new List<object>();
        await using(var r=await cmd.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),settlementDate=r.GetFieldValue<DateOnly>(1),amount=r.GetString(2),
                reference=r.GetString(3),description=r.GetString(4),journalId=r.IsDBNull(5)?(Guid?)null:r.GetGuid(5),
                journalStatus=r.IsDBNull(6)?null:r.GetString(6),isReversed=!r.IsDBNull(7),
                reversedAt=r.IsDBNull(7)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(7),
                reversalReason=r.IsDBNull(8)?null:r.GetString(8)});
        await tx.CommitAsync(ct);return Results.Ok(rows);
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
               AND NOT EXISTS (
                   SELECT 1
                     FROM treasury_instrument_invoice_allocations a
                     JOIN treasury_instrument_invoice_allocation_reversals r
                       ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
                    WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
               )
             FOR UPDATE OF s
            """, c, tx))
        {
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            cmd.Parameters.AddWithValue("invoice", invoiceId); cmd.Parameters.AddWithValue("settlement", settlementId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound();
            type = r.GetString(0); currency = r.GetString(1).Trim(); date = r.GetFieldValue<DateOnly>(2); amount = r.GetDecimal(3);
        }

        var lines = type == "SALE"
            ? new List<SourceLine> { new(input.CashOrBankAccountId, amount, 0m, "وجه نقد یا بانک بابت دریافت مشتری", input.CashOrBankFixedDetailId, input.CashOrBankDimensionIds), new(input.CounterpartyAccountId, 0m, amount, "کاهش حساب دریافتنی مشتری", input.CounterpartyFixedDetailId, input.CounterpartyDimensionIds) }
            : new List<SourceLine> { new(input.CounterpartyAccountId, amount, 0m, "کاهش حساب پرداختنی تأمین‌کننده", input.CounterpartyFixedDetailId, input.CounterpartyDimensionIds), new(input.CashOrBankAccountId, 0m, amount, "وجه نقد یا بانک بابت پرداخت", input.CashOrBankFixedDetailId, input.CashOrBankDimensionIds) };
        if (lines.Select(x => x.AccountId).Distinct().Count() != lines.Count)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["حساب بانک/صندوق و حساب طرف حساب باید مجزا باشند."] });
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
            ? new List<SourceLine> { new(input.InstrumentAccountId, amount, 0m, "اسناد دریافتنی", input.InstrumentFixedDetailId, input.InstrumentDimensionIds), new(input.CounterpartyAccountId, 0m, amount, "کاهش حساب دریافتنی طرف حساب", input.CounterpartyFixedDetailId, input.CounterpartyDimensionIds) }
            : new List<SourceLine> { new(input.CounterpartyAccountId, amount, 0m, "کاهش حساب پرداختنی طرف حساب", input.CounterpartyFixedDetailId, input.CounterpartyDimensionIds), new(input.InstrumentAccountId, 0m, amount, "اسناد پرداختنی", input.InstrumentFixedDetailId, input.InstrumentDimensionIds) };
        if (lines.Select(x => x.AccountId).Distinct().Count() != lines.Count)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["حساب اسناد و حساب طرف حساب باید مجزا باشند."] });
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

    private static async Task<IResult> InventoryDraft(Guid companyId,Guid documentId,InventoryDraftRequest input,
        ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
    {
        if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
        await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
        if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct)||
           !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"JOURNALS_CREATE",ct))return Results.Forbid();
        string type;DateOnly date;string status;decimal total;string currency;
        await using(var cmd=new NpgsqlCommand("""
          SELECT d.document_type,d.document_date,d.document_status,coalesce(sum(m.extended_cost),0),co.functional_currency
            FROM inventory_documents d JOIN companies co ON co.tenant_id=d.tenant_id AND co.id=d.company_id
            LEFT JOIN inventory_stock_movements m ON m.tenant_id=d.tenant_id AND m.company_id=d.company_id AND m.document_id=d.id
           WHERE d.tenant_id=@t AND d.company_id=@c AND d.id=@id
           GROUP BY d.document_type,d.document_date,d.document_status,co.functional_currency
          """,c,tx))
        {cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",documentId);await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();type=r.GetString(0);date=r.GetFieldValue<DateOnly>(1);status=r.GetString(2);total=r.GetDecimal(3);currency=r.GetString(4).Trim();}
        if(status!="POSTED")return Results.Conflict(new{error="ابتدا سند انبار را قطعی کنید."});
        if(type=="TRANSFER")return Results.ValidationProblem(new Dictionary<string,string[]>{{"documentType",["انتقال بین انبارهای یک شرکت اثر حسابداری ندارد و سند دفترکل برای آن ساخته نمی‌شود."]}});
        if(type is not ("RECEIPT" or "ISSUE")||total<=0)return Results.Conflict(new{error="سند فاقد گردش ارزش‌گذاری‌شده معتبر است."});
        var mappings=new Dictionary<string,Guid>();
        await using(var cmd=new NpgsqlCommand("SELECT mapping_role,account_id FROM inventory_account_mappings WHERE tenant_id=@t AND company_id=@c",c,tx))
        {cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))mappings[r.GetString(0)]=r.GetGuid(1);}
        if(!mappings.TryGetValue("INVENTORY_ASSET",out var asset)||
           (type=="RECEIPT"&&!mappings.TryGetValue("INVENTORY_RECEIPT_CLEARING",out _))||
           (type=="ISSUE"&&!mappings.TryGetValue("INVENTORY_COGS",out _)))
           return Results.Conflict(new{error="اتصال حساب‌های موجودی، واسط رسید و بهای تمام‌شده را در تنظیمات انبار کامل کنید."});
        var lines=new List<SourceLine>();var expected=new Dictionary<Guid,string>();
        if(type=="RECEIPT")
        {var clearing=mappings["INVENTORY_RECEIPT_CLEARING"];lines.Add(new(asset,total,0m,"افزایش موجودی کالا"));lines.Add(new(clearing,0m,total,"حساب واسط رسید کالا"));expected[asset]="ASSET";expected[clearing]="LIABILITY";}
        else
        {var cogs=mappings["INVENTORY_COGS"];lines.Add(new(cogs,total,0m,"بهای تمام‌شده کالای خروجی"));lines.Add(new(asset,0m,total,"کاهش موجودی کالا"));expected[cogs]="EXPENSE";expected[asset]="ASSET";}
        var result=await CreateSourceDraft(c,tx,tenant,companyId,actor,input.FiscalPeriodId,input.EntryNumber,
            input.EntryDate??date,currency,$"سند حسابداری انبار {type} #{documentId}","INVENTORY_DOCUMENT",documentId,null,null,lines,expected,ct);
        if(result is not null)return result;
        Guid journalId;await using(var find=new NpgsqlCommand("SELECT id FROM journal_entries WHERE tenant_id=@t AND company_id=@c AND source_inventory_document_id=@id",c,tx)){find.Parameters.AddWithValue("t",tenant);find.Parameters.AddWithValue("c",companyId);find.Parameters.AddWithValue("id",documentId);journalId=(Guid)(await find.ExecuteScalarAsync(ct)??throw new InvalidOperationException("Inventory source journal draft was not found after creation."));}
        await tx.CommitAsync(ct);return Results.Ok(new{id=journalId,sourceType="INVENTORY_DOCUMENT",sourceId=documentId,status="DRAFT",amount=total.ToString(System.Globalization.CultureInfo.InvariantCulture)});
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
            if (found.Count != ids.Length || expectedClasses.Any(x => !found.TryGetValue(x.Key,out var a) || a.Class != x.Value))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accounts"] = ["حساب‌ها باید فعال، قابل ثبت و دارای طبقه صحیح باشند."] });
        }

        foreach (var line in lines)
        {
            var dimensions = (line.DimensionIds ?? []).Distinct().ToArray();
            if (dimensions.Length != (line.DimensionIds?.Count ?? 0) || dimensions.Any(x => x == Guid.Empty))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["details"] = ["ابعاد تحلیلی نباید خالی یا تکراری باشند."] });
            var detailMode = await GetAccountDetailMode(c, tx, tenant, company, line.AccountId, ct);
            if (detailMode == "NONE" && (line.FixedDetailId is not null || dimensions.Length > 0))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["details"] = ["این حساب تفصیلی نمی‌پذیرد."] });
            if (detailMode == "FIXED")
            {
                if (line.FixedDetailId is not Guid fixedId || dimensions.Length > 0 ||
                    !await Exists(c, tx, """
                        SELECT 1 FROM fixed_account_details
                         WHERE tenant_id=@t AND company_id=@c AND account_id=@a AND id=@id AND is_active
                        """, tenant, company, line.AccountId, fixedId, ct))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["details"] = ["برای حساب دارای تفصیلی ثابت، یک تفصیلی فعال همان حساب انتخاب کنید."] });
            }
            else if (detailMode == "FLOATING")
            {
                if (line.FixedDetailId is not null || dimensions.Length == 0)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["details"] = ["برای حساب دارای تفصیلی شناور، حداقل یک بُعد تحلیلی لازم است."] });
                await using var dimensionCheck = new NpgsqlCommand("""
                    SELECT count(*) FROM floating_dimensions
                     WHERE tenant_id=@t AND company_id=@c AND id=ANY(@ids) AND is_active
                    """, c, tx);
                dimensionCheck.Parameters.AddWithValue("t",tenant); dimensionCheck.Parameters.AddWithValue("c",company);
                dimensionCheck.Parameters.AddWithValue("ids",dimensions);
                if (Convert.ToInt32(await dimensionCheck.ExecuteScalarAsync(ct)) != dimensions.Length)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["details"] = ["تمام ابعاد شناور باید فعال و متعلق به همین شرکت باشند."] });
            }
        }

        var sourceKey = $"source:{sourceType.ToLowerInvariant()}:{sourceId:N}";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{sourceKey}|{number}|{entryDate:yyyy-MM-dd}|{periodId:N}|{currency}|{string.Join(";",lines.Select(x=>$"{x.AccountId:N}:{x.Debit.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{x.Credit.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{x.FixedDetailId}:{string.Join(",",(x.DimensionIds ?? []).OrderBy(v=>v))}"))}"))).ToLowerInvariant();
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
              source_invoice_id,source_invoice_settlement_id,source_treasury_instrument_id,source_inventory_document_id)
            VALUES(@id,@t,@c,@period,@number,@date,@currency,'DRAFT',@description,@key,@fingerprint,@actor,
              @invoice,@settlement,@instrument,@inventory)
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
            insert.Parameters.AddWithValue("inventory",sourceType=="INVENTORY_DOCUMENT"?(object)sourceId:DBNull.Value);
            try { await insert.ExecuteNonQueryAsync(ct); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            { return Results.Conflict(new { error = "برای سند منبع یا شماره سند قبلاً پیش‌نویس ثبت شده است." }); }
        }

        for (var i=0;i<lines.Count;i++)
        {
            var line=lines[i];
            await using var insertLine=new NpgsqlCommand("""
                INSERT INTO journal_lines(tenant_id,company_id,journal_entry_id,line_number,account_id,debit_amount,credit_amount,description)
                VALUES(@t,@c,@j,@n,@account,@debit,@credit,@description) RETURNING id
                """,c,tx);
            insertLine.Parameters.AddWithValue("t",tenant); insertLine.Parameters.AddWithValue("c",company);
            insertLine.Parameters.AddWithValue("j",journalId); insertLine.Parameters.AddWithValue("n",i+1);
            insertLine.Parameters.AddWithValue("account",line.AccountId); insertLine.Parameters.AddWithValue("debit",line.Debit);
            insertLine.Parameters.AddWithValue("credit",line.Credit); insertLine.Parameters.AddWithValue("description",line.Description);
            var lineId=(Guid)(await insertLine.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Journal line insert returned no identifier."));
            if (line.FixedDetailId is Guid fixedDetailId)
            {
                await using var fixedInsert=new NpgsqlCommand("""
                    INSERT INTO journal_line_fixed_details(tenant_id,company_id,journal_line_id,fixed_detail_id)
                    VALUES(@t,@c,@line,@detail)
                    """,c,tx);
                fixedInsert.Parameters.AddWithValue("t",tenant); fixedInsert.Parameters.AddWithValue("c",company);
                fixedInsert.Parameters.AddWithValue("line",lineId); fixedInsert.Parameters.AddWithValue("detail",fixedDetailId);
                await fixedInsert.ExecuteNonQueryAsync(ct);
            }
            foreach (var dimensionId in (line.DimensionIds ?? []).Distinct())
            {
                await using var dimensionInsert=new NpgsqlCommand("""
                    INSERT INTO journal_line_dimensions(tenant_id,company_id,journal_line_id,dimension_id)
                    VALUES(@t,@c,@line,@dimension)
                    """,c,tx);
                dimensionInsert.Parameters.AddWithValue("t",tenant); dimensionInsert.Parameters.AddWithValue("c",company);
                dimensionInsert.Parameters.AddWithValue("line",lineId); dimensionInsert.Parameters.AddWithValue("dimension",dimensionId);
                await dimensionInsert.ExecuteNonQueryAsync(ct);
            }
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
    private static async Task<string> GetAccountDetailMode(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid account,CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand("SELECT detail_mode FROM accounts WHERE tenant_id=@t AND company_id=@c AND id=@a",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",account);
        return (string?)await cmd.ExecuteScalarAsync(ct) ?? "";
    }
    private static async Task<bool> Exists(NpgsqlConnection c,NpgsqlTransaction tx,string sql,Guid tenant,Guid company,Guid account,Guid detail,CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand(sql,c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",account);cmd.Parameters.AddWithValue("id",detail);
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }
    private sealed record SourceLine(Guid AccountId,decimal Debit,decimal Credit,string Description,Guid? FixedDetailId=null,List<Guid>? DimensionIds=null);
}
public sealed record InvoiceDraftRequest(Guid FiscalPeriodId,string? EntryNumber,DateOnly? EntryDate,Guid CounterpartyAccountId,Guid? OperatingAccountId,Guid? TaxAccountId,
 Guid? CounterpartyFixedDetailId=null,List<Guid>? CounterpartyDimensionIds=null,Guid? OperatingFixedDetailId=null,List<Guid>? OperatingDimensionIds=null,
 Guid? TaxFixedDetailId=null,List<Guid>? TaxDimensionIds=null);
public sealed record SettlementDraftRequest(Guid FiscalPeriodId,string? EntryNumber,DateOnly? EntryDate,Guid CounterpartyAccountId,Guid CashOrBankAccountId,
 Guid? CounterpartyFixedDetailId=null,List<Guid>? CounterpartyDimensionIds=null,Guid? CashOrBankFixedDetailId=null,List<Guid>? CashOrBankDimensionIds=null);
public sealed record TreasuryDraftRequest(Guid FiscalPeriodId,string? EntryNumber,DateOnly? EntryDate,Guid CounterpartyAccountId,Guid InstrumentAccountId,
 Guid? CounterpartyFixedDetailId=null,List<Guid>? CounterpartyDimensionIds=null,Guid? InstrumentFixedDetailId=null,List<Guid>? InstrumentDimensionIds=null);

public sealed record InventoryDraftRequest(Guid FiscalPeriodId,string? EntryNumber,DateOnly? EntryDate);
