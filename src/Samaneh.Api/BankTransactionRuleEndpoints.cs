using System.Security.Claims;
using Npgsql;

public static class BankTransactionRuleEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/bank/rules").RequireAuthorization();

        group.MapGet("/", async Task<IResult> (Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "BANK_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT r.id,r.rule_name,r.category,r.match_type,r.match_value,r.direction,r.counterpart_account_id,
                       a.account_code,a.account_name,r.priority,r.is_active
                  FROM bank_transaction_rules r
                  JOIN accounts a ON a.tenant_id=r.tenant_id AND a.company_id=r.company_id AND a.id=r.counterpart_account_id
                 WHERE r.tenant_id=@t AND r.company_id=@c
                 ORDER BY r.priority,r.rule_name,r.id
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<object>();
            while (await reader.ReadAsync(ct))
                rows.Add(new { id=reader.GetGuid(0), name=reader.GetString(1), category=reader.GetString(2),
                    matchType=reader.GetString(3), matchValue=reader.GetString(4), direction=reader.GetString(5),
                    counterpartAccountId=reader.GetGuid(6), accountCode=reader.GetString(7), accountName=reader.GetString(8),
                    priority=reader.GetInt32(9), isActive=reader.GetBoolean(10) });
            await reader.CloseAsync(); await tx.CommitAsync(ct);
            return Results.Ok(rows);
        });

        group.MapPost("/", async Task<IResult> (Guid companyId, CreateBankRule input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var name=input.Name?.Trim(); var value=input.MatchValue?.Trim();
            var category=input.Category?.Trim().ToUpperInvariant(); var matchType=input.MatchType?.Trim().ToUpperInvariant();
            var direction=input.Direction?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(name) || name.Length>120 || string.IsNullOrWhiteSpace(value) || value.Length>160 ||
                !new[]{"BANK_FEE","INTEREST_INCOME","TAX","TRANSFER","OTHER"}.Contains(category) ||
                !new[]{"DESCRIPTION_CONTAINS","DESCRIPTION_PREFIX","EXACT_REFERENCE"}.Contains(matchType) ||
                !new[]{"ANY","DEPOSIT","WITHDRAWAL"}.Contains(direction) || input.Priority is <1 or >10000)
                return Results.ValidationProblem(new Dictionary<string,string[]> { ["rule"]=["مشخصات قاعده معتبر نیست."] });
            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_MANAGE",ct))return Results.Forbid();
            await using(var account=new NpgsqlCommand("""
                SELECT 1 FROM accounts WHERE tenant_id=@t AND company_id=@c AND id=@a
                  AND is_active=true AND is_postable=true AND detail_mode='NONE'
                FOR KEY SHARE
                """,c,tx))
            {
                account.Parameters.AddWithValue("t",tenant);account.Parameters.AddWithValue("c",companyId);
                account.Parameters.AddWithValue("a",input.CounterpartAccountId);
                if(await account.ExecuteScalarAsync(ct)is null)
                    return Results.ValidationProblem(new Dictionary<string,string[]> { ["counterpartAccountId"]=["حساب مقابل باید در همین شرکت فعال، قابل ثبت و بدون تفصیلی اجباری باشد."] });
            }
            var id=Guid.NewGuid();
            try
            {
                await using var insert=new NpgsqlCommand("""
                    INSERT INTO bank_transaction_rules(id,tenant_id,company_id,rule_name,category,match_type,match_value,direction,counterpart_account_id,priority,created_by)
                    VALUES(@id,@t,@c,@name,@category,@type,@value,@direction,@account,@priority,@actor)
                    """,c,tx);
                insert.Parameters.AddWithValue("id",id);insert.Parameters.AddWithValue("t",tenant);insert.Parameters.AddWithValue("c",companyId);
                insert.Parameters.AddWithValue("name",name!);insert.Parameters.AddWithValue("category",category!);
                insert.Parameters.AddWithValue("type",matchType!);insert.Parameters.AddWithValue("value",value!);
                insert.Parameters.AddWithValue("direction",direction!);insert.Parameters.AddWithValue("account",input.CounterpartAccountId);
                insert.Parameters.AddWithValue("priority",input.Priority);insert.Parameters.AddWithValue("actor",actor);
                await insert.ExecuteNonQueryAsync(ct);
            }
            catch(PostgresException ex) when(ex.SqlState==PostgresErrorCodes.UniqueViolation)
            { return Results.Conflict(new {error="قاعده‌ای با مشخصات یکتا در این شرکت وجود دارد."}); }
            await Audit(c,tx,tenant,companyId,actor,"BANK_RULE_CREATED",id,new {name,category,matchType,matchValue=value,direction, input.CounterpartAccountId,input.Priority},ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/companies/{companyId}/bank/rules/{id}",new{id,name,category,matchType,matchValue=value,direction,counterpartAccountId=input.CounterpartAccountId,priority=input.Priority,isActive=true});
        });

        group.MapPatch("/{ruleId:guid}/active", async Task<IResult> (Guid companyId, Guid ruleId, SetBankRuleActive input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_MANAGE",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                UPDATE bank_transaction_rules SET is_active=@active,updated_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND id=@id RETURNING rule_name
                """,c,tx);
            cmd.Parameters.AddWithValue("active",input.IsActive);cmd.Parameters.AddWithValue("t",tenant);
            cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",ruleId);
            var name=await cmd.ExecuteScalarAsync(ct) as string;
            if(name is null)return Results.NotFound();
            await Audit(c,tx,tenant,companyId,actor,"BANK_RULE_ACTIVE_CHANGED",ruleId,new {input.IsActive},ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new{id=ruleId,name,isActive=input.IsActive});
        });

        group.MapPost("/preview", async Task<IResult> (Guid companyId, PreviewBankRules input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            if(input.StatementId==Guid.Empty)return Results.ValidationProblem(new Dictionary<string,string[]> { ["statementId"]=["شناسه صورت‌حساب الزامی است."] });
            await using var c=await ds.OpenConnectionAsync(ct);
            await using var tx=await c.BeginTransactionAsync(ct);
            await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_READ",ct))return Results.Forbid();
            var lines=new List<(Guid Id,int Number,DateOnly Date,string Ref,string Description,decimal Amount)>();
            await using(var cmd=new NpgsqlCommand("""
                SELECT l.id,l.line_number,l.transaction_date,l.bank_reference,l.description,l.amount
                  FROM bank_statement_lines l
                  JOIN bank_statements s ON s.tenant_id=l.tenant_id AND s.company_id=l.company_id AND s.id=l.statement_id
                 WHERE l.tenant_id=@t AND l.company_id=@c AND l.statement_id=@s
                   AND NOT EXISTS(SELECT 1 FROM bank_reconciliation_matches m WHERE m.tenant_id=l.tenant_id AND m.company_id=l.company_id AND m.bank_statement_line_id=l.id)
                   AND NOT EXISTS(SELECT 1 FROM journal_entries j WHERE j.tenant_id=l.tenant_id AND j.company_id=l.company_id AND j.source_bank_statement_line_id=l.id)
                 ORDER BY l.transaction_date,l.line_number
                """,c,tx))
            {
                cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("s",input.StatementId);
                await using var reader=await cmd.ExecuteReaderAsync(ct);
                while(await reader.ReadAsync(ct))lines.Add((reader.GetGuid(0),reader.GetInt32(1),reader.GetFieldValue<DateOnly>(2),reader.GetString(3),reader.GetString(4),reader.GetDecimal(5)));
            }
            var rules=new List<(Guid Id,string Name,string Category,string Type,string Value,string Direction,Guid Account,string Code,string AccountName,int Priority)>();
            await using(var cmd=new NpgsqlCommand("""
                SELECT r.id,r.rule_name,r.category,r.match_type,r.match_value,r.direction,r.counterpart_account_id,a.account_code,a.account_name,r.priority
                  FROM bank_transaction_rules r JOIN accounts a
                    ON a.tenant_id=r.tenant_id AND a.company_id=r.company_id AND a.id=r.counterpart_account_id
                 WHERE r.tenant_id=@t AND r.company_id=@c AND r.is_active=true
                   AND a.is_active=true AND a.is_postable=true AND a.detail_mode='NONE'
                 ORDER BY r.priority,r.id
                """,c,tx))
            {
                cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                await using var reader=await cmd.ExecuteReaderAsync(ct);
                while(await reader.ReadAsync(ct))rules.Add((reader.GetGuid(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetString(4),reader.GetString(5),reader.GetGuid(6),reader.GetString(7),reader.GetString(8),reader.GetInt32(9)));
            }
            await tx.CommitAsync(ct);
            var results=new List<object>();var proposed=0;var ambiguous=0;var unmatched=0;
            foreach(var line in lines)
            {
                var direction=line.Amount>0?"DEPOSIT":"WITHDRAWAL";
                var candidates=rules.Where(r=>(r.Direction=="ANY"||r.Direction==direction)&&
                    (r.Type=="EXACT_REFERENCE"?string.Equals(line.Ref,r.Value,StringComparison.OrdinalIgnoreCase):
                     r.Type=="DESCRIPTION_PREFIX"?line.Description.StartsWith(r.Value,StringComparison.OrdinalIgnoreCase):
                     line.Description.Contains(r.Value,StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(r=>r.Priority).ToList();
                var best=candidates.Count==0?Array.Empty<(Guid Id,string Name,string Category,string Type,string Value,string Direction,Guid Account,string Code,string AccountName,int Priority)>():
                    candidates.Where(x=>x.Priority==candidates[0].Priority).ToArray();
                var status=best.Length==0?"NO_RULE":best.Length>1?"AMBIGUOUS":"PROPOSED";
                if(status=="PROPOSED")proposed++;else if(status=="AMBIGUOUS")ambiguous++;else unmatched++;
                results.Add(new {lineId=line.Id,lineNumber=line.Number,transactionDate=line.Date,bankReference=line.Ref,description=line.Description,
                    amount=line.Amount.ToString("0.################",System.Globalization.CultureInfo.InvariantCulture),direction,status,
                    candidateCount=best.Length,candidates=best.Select(x=>new{id=x.Id,name=x.Name,category=x.Category,accountId=x.Account,accountCode=x.Code,accountName=x.AccountName,priority=x.Priority})});
            }
            return Results.Ok(new {statementId=input.StatementId,summary=new{total=lines.Count,proposed,ambiguous,withoutRule=unmatched},rows=results});
        });
    }

    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,Guid id,object payload,CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
            VALUES(@t,@c,@actor,@type,'BANK_TRANSACTION_RULE',@id,@payload::jsonb)
            """,c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("actor",actor);
        cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("id",id);
        cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));
        await cmd.ExecuteNonQueryAsync(ct);
    }
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
}
public sealed record CreateBankRule(string? Name,string? Category,string? MatchType,string? MatchValue,string? Direction,Guid CounterpartAccountId,int Priority);
public sealed record SetBankRuleActive(bool IsActive);
public sealed record PreviewBankRules(Guid StatementId);
