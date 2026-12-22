using System.Security.Claims;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;

public static class BankReconciliationEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/bank").RequireAuthorization();

        group.MapGet("/accounts", async Task<IResult> (Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "BANK_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT b.id,b.bank_name,b.account_title,b.account_number_masked,b.currency_code,
                       b.ledger_account_id,a.account_code,a.account_name,b.is_active
                  FROM bank_accounts b
                  JOIN accounts a ON a.tenant_id=b.tenant_id AND a.company_id=b.company_id AND a.id=b.ledger_account_id
                 WHERE b.tenant_id=@t AND b.company_id=@c
                 ORDER BY b.bank_name,b.account_title
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<object>();
            while (await r.ReadAsync(ct))
                rows.Add(new { id=r.GetGuid(0), bankName=r.GetString(1), title=r.GetString(2),
                    accountNumberMasked=r.GetString(3), currency=r.GetString(4), ledgerAccountId=r.GetGuid(5),
                    ledgerAccountCode=r.GetString(6), ledgerAccountName=r.GetString(7), isActive=r.GetBoolean(8) });
            await r.CloseAsync(); await tx.CommitAsync(ct);
            return Results.Ok(rows);
        });

        group.MapPost("/accounts", async Task<IResult> (Guid companyId, CreateBankAccount input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var bank=input.BankName?.Trim(); var title=input.AccountTitle?.Trim(); var masked=input.AccountNumberMasked?.Trim() ?? "";
            var currency=input.CurrencyCode?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(bank) || bank.Length>160 || string.IsNullOrWhiteSpace(title) || title.Length>160 ||
                masked.Length>80 || currency is null || currency.Length!=3 || !currency.All(char.IsAsciiLetter))
                return Results.ValidationProblem(new Dictionary<string,string[]> { ["bankAccount"]=["اطلاعات حساب بانکی معتبر نیست."] });
            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if (!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_MANAGE",ct)) return Results.Forbid();
            await using (var verify=new NpgsqlCommand("""
                SELECT 1 FROM accounts WHERE tenant_id=@t AND company_id=@c AND id=@a
                  AND is_active=true AND is_postable=true AND account_class='ASSET' AND detail_mode='NONE'
                """,c,tx))
            {
                verify.Parameters.AddWithValue("t",tenant); verify.Parameters.AddWithValue("c",companyId);
                verify.Parameters.AddWithValue("a",input.LedgerAccountId);
                if (await verify.ExecuteScalarAsync(ct) is null)
                    return Results.ValidationProblem(new Dictionary<string,string[]> { ["ledgerAccountId"]=["حساب دفتر کل باید فعال، قابل ثبت، از نوع دارایی و بدون تفصیلی اجباری باشد."] });
            }
            var id=Guid.NewGuid();
            try {
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO bank_accounts(id,tenant_id,company_id,ledger_account_id,bank_name,account_title,account_number_masked,currency_code,created_by)
                    VALUES(@id,@t,@c,@a,@bank,@title,@masked,@currency,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id); cmd.Parameters.AddWithValue("t",tenant); cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("a",input.LedgerAccountId); cmd.Parameters.AddWithValue("bank",bank!);
                cmd.Parameters.AddWithValue("title",title!); cmd.Parameters.AddWithValue("masked",masked);
                cmd.Parameters.AddWithValue("currency",currency!); cmd.Parameters.AddWithValue("actor",actor);
                await cmd.ExecuteNonQueryAsync(ct);
            } catch(PostgresException ex) when(ex.SqlState==PostgresErrorCodes.UniqueViolation) {
                return Results.Conflict(new { error="این حساب دفتر کل قبلاً به یک حساب بانکی متصل شده است." });
            }
            await Audit(c,tx,tenant,companyId,actor,"BANK_ACCOUNT_CREATED","BANK_ACCOUNT",id,new { input.LedgerAccountId, bankName=bank },ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/companies/{companyId}/bank/accounts/{id}",new { id, bankName=bank, accountTitle=title, accountNumberMasked=masked, currencyCode=currency, ledgerAccountId=input.LedgerAccountId });
        });

        group.MapPost("/statements/import", async Task<IResult> (Guid companyId, ImportBankStatement input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user,out var tenant,out var actor) || ds is null) return Results.Unauthorized();
            var reference=input.StatementReference?.Trim();
            if (string.IsNullOrWhiteSpace(reference) || reference.Length>120 || string.IsNullOrWhiteSpace(input.CurrencyCode) || input.CurrencyCode.Trim().Length!=3 || input.Rows is null || input.Rows.Count is <1 or >100000 ||
                input.Rows.Any(x=>x.Amount==0 || x.Description?.Length>500 || x.BankReference?.Length>160))
                return Results.ValidationProblem(new Dictionary<string,string[]> { ["statement"]=["مشخصات صورت‌حساب یا سطرهای آن معتبر نیست."] });
            if (input.Rows.Select(x=>x.LineNumber).Distinct().Count()!=input.Rows.Count ||
                input.Rows.Any(x=>x.LineNumber<1) ||
                !BankStatementBalanceValidator.IsConsistent(input.OpeningBalance,input.ClosingBalance,input.Rows,out _))
                return Results.ValidationProblem(new Dictionary<string,string[]> { ["rows"]=["شماره ردیف‌ها باید یکتا و مثبت باشند؛ مانده‌های پس از هر گردش و مانده پایانی نیز باید با مانده آغازین و جمع گردش‌ها سازگار باشند."] });

            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if (!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_IMPORT",ct)) return Results.Forbid();
            await using (var verify=new NpgsqlCommand("""
                SELECT 1 FROM bank_accounts WHERE tenant_id=@t AND company_id=@c AND id=@b
                  AND is_active=true AND currency_code=@currency FOR KEY SHARE
                """,c,tx))
            {
                verify.Parameters.AddWithValue("t",tenant); verify.Parameters.AddWithValue("c",companyId);
                verify.Parameters.AddWithValue("b",input.BankAccountId); verify.Parameters.AddWithValue("currency",input.CurrencyCode.Trim().ToUpperInvariant());
                if (await verify.ExecuteScalarAsync(ct) is null)
                    return Results.ValidationProblem(new Dictionary<string,string[]> { ["bankAccountId"]=["حساب بانکی فعال و ارز آن باید با صورت‌حساب منطبق باشد."] });
            }
            var id=Guid.NewGuid();
            try {
                await using var insert=new NpgsqlCommand("""
                    INSERT INTO bank_statements(id,tenant_id,company_id,bank_account_id,statement_reference,statement_date,opening_balance,closing_balance,row_count,imported_by)
                    VALUES(@id,@t,@c,@b,@ref,@date,@open,@close,@count,@actor)
                    """,c,tx);
                insert.Parameters.AddWithValue("id",id); insert.Parameters.AddWithValue("t",tenant); insert.Parameters.AddWithValue("c",companyId);
                insert.Parameters.AddWithValue("b",input.BankAccountId); insert.Parameters.AddWithValue("ref",reference!);
                insert.Parameters.AddWithValue("date",input.StatementDate); insert.Parameters.AddWithValue("open",input.OpeningBalance);
                insert.Parameters.AddWithValue("close",input.ClosingBalance); insert.Parameters.AddWithValue("count",input.Rows.Count);
                insert.Parameters.AddWithValue("actor",actor); await insert.ExecuteNonQueryAsync(ct);
            } catch(PostgresException ex) when(ex.SqlState==PostgresErrorCodes.UniqueViolation) {
                return Results.Conflict(new { error="این شماره صورت‌حساب برای حساب بانکی انتخاب‌شده قبلاً وارد شده است." });
            }
            foreach(var row in input.Rows.OrderBy(x=>x.LineNumber)) {
                var canonical=$"{row.TransactionDate:yyyy-MM-dd}|{row.BankReference?.Trim()}|{row.Description?.Trim()}|{row.Amount.ToString(CultureInfo.InvariantCulture)}|{row.RunningBalance?.ToString(CultureInfo.InvariantCulture)}";
                var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
                await using var line=new NpgsqlCommand("""
                    INSERT INTO bank_statement_lines(tenant_id,company_id,statement_id,line_number,transaction_date,bank_reference,description,amount,running_balance,fingerprint)
                    VALUES(@t,@c,@s,@n,@date,@ref,@description,@amount,@balance,@fingerprint)
                    """,c,tx);
                line.Parameters.AddWithValue("t",tenant); line.Parameters.AddWithValue("c",companyId); line.Parameters.AddWithValue("s",id);
                line.Parameters.AddWithValue("n",row.LineNumber); line.Parameters.AddWithValue("date",row.TransactionDate);
                line.Parameters.AddWithValue("ref",row.BankReference?.Trim()??""); line.Parameters.AddWithValue("description",row.Description?.Trim()??"");
                line.Parameters.AddWithValue("amount",row.Amount);
                line.Parameters.Add(new NpgsqlParameter("balance",NpgsqlDbType.Numeric){Value=(object?)row.RunningBalance??DBNull.Value});
                line.Parameters.AddWithValue("fingerprint",fingerprint);
                await line.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"BANK_STATEMENT_IMPORTED","BANK_STATEMENT",id,new { reference, rowCount=input.Rows.Count },ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/companies/{companyId}/bank/statements/{id}/reconciliation",new { id, reference, rowCount=input.Rows.Count, status="IMPORTED_NOT_RECONCILED" });
        });

        group.MapGet("/statements", async Task<IResult> (Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user,out var tenant,out var actor) || ds is null) return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if (!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_READ",ct)) return Results.Forbid();
            var rows=new List<object>();
            await using(var q=new NpgsqlCommand("""
                SELECT s.id,s.bank_account_id,b.bank_name,b.account_title,s.statement_reference,s.statement_date,
                       b.currency_code,s.opening_balance::text,s.closing_balance::text,count(l.id)::int
                  FROM bank_statements s
                  JOIN bank_accounts b ON b.tenant_id=s.tenant_id AND b.company_id=s.company_id AND b.id=s.bank_account_id
                  LEFT JOIN bank_statement_lines l ON l.tenant_id=s.tenant_id AND l.company_id=s.company_id AND l.statement_id=s.id
                 WHERE s.tenant_id=@t AND s.company_id=@c
                 GROUP BY s.id,b.bank_name,b.account_title,b.currency_code
                 ORDER BY s.statement_date DESC,s.imported_at DESC
                """,c,tx))
            {
                q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);
                await using var r=await q.ExecuteReaderAsync(ct);
                while(await r.ReadAsync(ct)) rows.Add(new {id=r.GetGuid(0),bankAccountId=r.GetGuid(1),bankName=r.GetString(2),
                    accountTitle=r.GetString(3),reference=r.GetString(4),statementDate=r.GetFieldValue<DateOnly>(5),
                    currency=r.GetString(6),openingBalance=r.GetString(7),closingBalance=r.GetString(8),lineCount=r.GetInt32(9)});
            }
            await tx.CommitAsync(ct);
            return Results.Ok(rows);
        });

        group.MapGet("/statements/{statementId:guid}/reconciliation", async Task<IResult> (Guid companyId, Guid statementId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user,out var tenant,out var actor) || ds is null) return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if (!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_READ",ct)) return Results.Forbid();
            await using var head=new NpgsqlCommand("""
                SELECT s.statement_reference,s.statement_date,s.opening_balance,s.closing_balance,b.bank_name,b.account_title,b.ledger_account_id
                  FROM bank_statements s JOIN bank_accounts b
                    ON b.tenant_id=s.tenant_id AND b.company_id=s.company_id AND b.id=s.bank_account_id
                 WHERE s.tenant_id=@t AND s.company_id=@c AND s.id=@s
                """,c,tx);
            head.Parameters.AddWithValue("t",tenant); head.Parameters.AddWithValue("c",companyId); head.Parameters.AddWithValue("s",statementId);
            string reference,bank,title; DateOnly statementDate; decimal opening,closing; Guid ledgerAccount;
            await using(var r=await head.ExecuteReaderAsync(ct)) {
                if(!await r.ReadAsync(ct)) return Results.NotFound();
                reference=r.GetString(0); statementDate=r.GetFieldValue<DateOnly>(1); opening=r.GetDecimal(2); closing=r.GetDecimal(3);
                bank=r.GetString(4); title=r.GetString(5); ledgerAccount=r.GetGuid(6);
            }
            var rows=new List<object>(); var matched=0; var suggested=0; var ambiguous=0; var unmatched=0;
            await using(var cmd=new NpgsqlCommand("""
                SELECT l.id,l.line_number,l.transaction_date,l.bank_reference,l.description,l.amount,l.running_balance,
                       m.general_ledger_line_id,
                       (SELECT count(*) FROM general_ledger_lines g
                         WHERE g.tenant_id=l.tenant_id AND g.company_id=l.company_id AND g.account_id=@account
                           AND g.entry_date BETWEEN l.transaction_date-3 AND l.transaction_date+3
                           AND ((l.amount>0 AND g.debit_amount=l.amount AND g.credit_amount=0)
                             OR (l.amount<0 AND g.credit_amount=abs(l.amount) AND g.debit_amount=0))
                           AND NOT EXISTS (SELECT 1 FROM bank_reconciliation_matches mx
                             WHERE mx.tenant_id=g.tenant_id AND mx.company_id=g.company_id AND mx.general_ledger_line_id=g.id)),
                       coalesce((SELECT array_agg(g.id ORDER BY g.entry_date,g.id) FROM general_ledger_lines g
                         WHERE g.tenant_id=l.tenant_id AND g.company_id=l.company_id AND g.account_id=@account
                           AND g.entry_date BETWEEN l.transaction_date-3 AND l.transaction_date+3
                           AND ((l.amount>0 AND g.debit_amount=l.amount AND g.credit_amount=0)
                             OR (l.amount<0 AND g.credit_amount=abs(l.amount) AND g.debit_amount=0))
                           AND NOT EXISTS (SELECT 1 FROM bank_reconciliation_matches mx
                             WHERE mx.tenant_id=g.tenant_id AND mx.company_id=g.company_id AND mx.general_ledger_line_id=g.id)), ARRAY[]::uuid[])
                  FROM bank_statement_lines l
                  LEFT JOIN bank_reconciliation_matches m
                    ON m.tenant_id=l.tenant_id AND m.company_id=l.company_id AND m.bank_statement_line_id=l.id
                 WHERE l.tenant_id=@t AND l.company_id=@c AND l.statement_id=@s
                 ORDER BY l.transaction_date,l.line_number
                """,c,tx)) {
                cmd.Parameters.AddWithValue("account",ledgerAccount); cmd.Parameters.AddWithValue("t",tenant);
                cmd.Parameters.AddWithValue("c",companyId); cmd.Parameters.AddWithValue("s",statementId);
                await using var r=await cmd.ExecuteReaderAsync(ct);
                while(await r.ReadAsync(ct)) {
                    var count=r.GetInt64(8); var candidates=r.GetFieldValue<Guid[]>(9); var isMatched=!r.IsDBNull(7);
                    var status=isMatched?"MATCHED":count==1?"SUGGESTED":count>1?"AMBIGUOUS":"UNMATCHED";
                    if(isMatched)matched++; else if(count==1)suggested++; else if(count>1)ambiguous++; else unmatched++;
                    rows.Add(new { id=r.GetGuid(0),lineNumber=r.GetInt32(1),transactionDate=r.GetFieldValue<DateOnly>(2),
                        bankReference=r.GetString(3),description=r.GetString(4),amount=Format(r.GetDecimal(5)),
                        runningBalance=r.IsDBNull(6)?null:Format(r.GetDecimal(6)),matchedLedgerLineId=isMatched?r.GetGuid(7):(Guid?)null,
                        candidateCount=count,candidateLedgerLineIds=candidates,status });
                }
            }
            await tx.CommitAsync(ct);
            return Results.Ok(new { statementId,reference,statementDate,bankName=bank,accountTitle=title,ledgerAccountId=ledgerAccount,
                openingBalance=Format(opening),closingBalance=Format(closing),summary=new { matched,suggested,ambiguous,unmatched,total=rows.Count },rows });
        });

        group.MapPost("/statements/{statementId:guid}/lines/{lineId:guid}/match", async Task<IResult> (
            Guid companyId,Guid statementId,Guid lineId,MatchBankLine input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_RECONCILE",ct))return Results.Forbid();
            await using var verify=new NpgsqlCommand("""
                SELECT l.amount,l.transaction_date,b.ledger_account_id
                  FROM bank_statement_lines l
                  JOIN bank_statements s ON s.tenant_id=l.tenant_id AND s.company_id=l.company_id AND s.id=l.statement_id
                  JOIN bank_accounts b ON b.tenant_id=s.tenant_id AND b.company_id=s.company_id AND b.id=s.bank_account_id
                 WHERE l.tenant_id=@t AND l.company_id=@c AND l.statement_id=@s AND l.id=@line
                 FOR UPDATE OF l
                """,c,tx);
            verify.Parameters.AddWithValue("t",tenant);verify.Parameters.AddWithValue("c",companyId);
            verify.Parameters.AddWithValue("s",statementId);verify.Parameters.AddWithValue("line",lineId);
            decimal amount;DateOnly date;Guid account;
            await using(var r=await verify.ExecuteReaderAsync(ct)){
                if(!await r.ReadAsync(ct))return Results.NotFound();
                amount=r.GetDecimal(0);date=r.GetFieldValue<DateOnly>(1);account=r.GetGuid(2);
            }
            await using(var ledger=new NpgsqlCommand("""
                SELECT 1 FROM general_ledger_lines g
                 WHERE g.tenant_id=@t AND g.company_id=@c AND g.id=@gl AND g.account_id=@account
                   AND g.entry_date BETWEEN @date-3 AND @date+3
                   AND ((@amount>0 AND g.debit_amount=@amount AND g.credit_amount=0)
                     OR (@amount<0 AND g.credit_amount=abs(@amount) AND g.debit_amount=0))
                   AND NOT EXISTS(SELECT 1 FROM bank_reconciliation_matches m
                     WHERE m.tenant_id=g.tenant_id AND m.company_id=g.company_id AND m.general_ledger_line_id=g.id)
                """,c,tx)){
                ledger.Parameters.AddWithValue("t",tenant);ledger.Parameters.AddWithValue("c",companyId);
                ledger.Parameters.AddWithValue("gl",input.GeneralLedgerLineId);ledger.Parameters.AddWithValue("account",account);
                ledger.Parameters.AddWithValue("date",date);ledger.Parameters.AddWithValue("amount",amount);
                if(await ledger.ExecuteScalarAsync(ct)is null)
                    return Results.ValidationProblem(new Dictionary<string,string[]> { ["generalLedgerLineId"]=["سطر دفتر کل باید متعلق به همین حساب، مبلغ و جهت گردش منطبق داشته و در بازه سه‌روزه باشد و قبلاً تطبیق نخورده باشد."] });
            }
            try{
                await using var insert=new NpgsqlCommand("""
                    INSERT INTO bank_reconciliation_matches(tenant_id,company_id,bank_statement_line_id,general_ledger_line_id,matched_by,match_method)
                    VALUES(@t,@c,@line,@gl,@actor,@method)
                    """,c,tx);
                insert.Parameters.AddWithValue("t",tenant);insert.Parameters.AddWithValue("c",companyId);
                insert.Parameters.AddWithValue("line",lineId);insert.Parameters.AddWithValue("gl",input.GeneralLedgerLineId);
                insert.Parameters.AddWithValue("actor",actor);insert.Parameters.AddWithValue("method",input.ConfirmedSuggestion?"CONFIRMED_SUGGESTION":"MANUAL");
                await insert.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){
                return Results.Conflict(new {error="این سطر بانکی یا سطر دفتر کل قبلاً با تراکنش دیگری تطبیق داده شده است."});
            }
            await Audit(c,tx,tenant,companyId,actor,"BANK_LINE_MATCHED","BANK_STATEMENT_LINE",lineId,new { input.GeneralLedgerLineId },ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { lineId,matchedLedgerLineId=input.GeneralLedgerLineId,status="MATCHED" });
        });
    }

    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
            VALUES(@t,@c,@actor,@type,@entity,@id,@payload::jsonb)
            """,c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("actor",actor);
        cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);
        cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));
        await cmd.ExecuteNonQueryAsync(ct);
    }
    private static string Format(decimal v)=>v.ToString("0.################",CultureInfo.InvariantCulture);
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
}

public sealed record CreateBankAccount(Guid LedgerAccountId,string? BankName,string? AccountTitle,string? AccountNumberMasked,string? CurrencyCode);
public sealed record BankStatementRow(int LineNumber,DateOnly TransactionDate,string? BankReference,string? Description,decimal Amount,decimal? RunningBalance);
public sealed record ImportBankStatement(Guid BankAccountId,string? StatementReference,DateOnly StatementDate,decimal OpeningBalance,decimal ClosingBalance,string CurrencyCode,IReadOnlyList<BankStatementRow>? Rows);
public sealed record MatchBankLine(Guid GeneralLedgerLineId,bool ConfirmedSuggestion=false);
