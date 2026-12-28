using System.Security.Claims;
using Npgsql;

public static class ContractEndpoints
{
    public static void Map(WebApplication app)
    {
        var group=app.MapGroup("/api/companies/{companyId:guid}/contracts").RequireAuthorization();
        group.MapGet("/",async Task<IResult>(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CONTRACT_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT x.id,x.contract_number,x.title,x.partner_id,p.display_name,x.contract_type,x.status,
                       x.start_date,x.end_date,x.currency_code,x.created_at,x.updated_at,
                       (SELECT max(v.version_number) FROM business_contract_versions v
                         WHERE v.tenant_id=x.tenant_id AND v.company_id=x.company_id AND v.contract_id=x.id AND v.status='APPROVED')
                  FROM business_contracts x JOIN business_partners p
                    ON p.tenant_id=x.tenant_id AND p.company_id=x.company_id AND p.id=x.partner_id
                 WHERE x.tenant_id=@t AND x.company_id=@c ORDER BY x.updated_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),number=r.GetString(1),title=r.GetString(2),partnerId=r.GetGuid(3),
                    partnerName=r.GetString(4),type=r.GetString(5),status=r.GetString(6),startDate=r.IsDBNull(7)?(DateOnly?)null:r.GetFieldValue<DateOnly>(7),
                    endDate=r.IsDBNull(8)?(DateOnly?)null:r.GetFieldValue<DateOnly>(8),currency=r.IsDBNull(9)?null:r.GetString(9),
                    createdAt=r.GetFieldValue<DateTimeOffset>(10),updatedAt=r.GetFieldValue<DateTimeOffset>(11),approvedVersion=r.IsDBNull(12)?(int?)null:r.GetInt32(12)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        group.MapPost("/",async Task<IResult>(Guid companyId,CreateContract input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var number=input.ContractNumber?.Trim();var title=input.Title?.Trim();var type=Normalize(input.Type)??"GENERAL";var currency=Normalize(input.CurrencyCode);
            if(string.IsNullOrWhiteSpace(number)||number.Length>50||string.IsNullOrWhiteSpace(title)||title.Length>200||
               !Types.Contains(type)||(input.EndDate is not null&&input.StartDate is not null&&input.EndDate<input.StartDate)||
               (currency is not null&&currency.Length!=3))return Results.BadRequest(new{error="اطلاعات قرارداد معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CONTRACT_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO business_contracts(id,tenant_id,company_id,contract_number,title,partner_id,contract_type,start_date,end_date,currency_code,owner_id,created_by)
                    VALUES(@id,@t,@c,@number,@title,@partner,@type,@start,@end,@currency,@owner,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("number",number!);cmd.Parameters.AddWithValue("title",title!);cmd.Parameters.AddWithValue("partner",input.PartnerId);
                cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("start",(object?)input.StartDate??DBNull.Value);
                cmd.Parameters.AddWithValue("end",(object?)input.EndDate??DBNull.Value);cmd.Parameters.AddWithValue("currency",(object?)currency??DBNull.Value);
                cmd.Parameters.AddWithValue("owner",(object?)input.OwnerId??DBNull.Value);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره قرارداد در این شرکت تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["طرف حساب و ارز باید در همین شرکت تعریف شده باشند."]}});}
            await Audit(c,tx,tenant,companyId,actor,"CONTRACT_CREATED",id,new{number,title,type},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/contracts/{id}",new{id,number,title,status="DRAFT"});
        });
        group.MapPost("/{contractId:guid}/versions",async Task<IResult>(Guid companyId,Guid contractId,CreateContractVersion input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            if(string.IsNullOrWhiteSpace(input.Terms)||input.Terms.Length>100000)return Results.BadRequest(new{error="متن مفاد قرارداد الزامی است و نباید بیش از ۱۰۰ هزار نویسه باشد."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CONTRACT_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO business_contract_versions(id,tenant_id,company_id,contract_id,version_number,terms,effective_from,effective_to,created_by)
                    SELECT @id,@t,@c,x.id,COALESCE(max(v.version_number),0)+1,@terms,@from,@to,@actor
                      FROM business_contracts x LEFT JOIN business_contract_versions v
                        ON v.tenant_id=x.tenant_id AND v.company_id=x.company_id AND v.contract_id=x.id
                     WHERE x.tenant_id=@t AND x.company_id=@c AND x.id=@contract
                     GROUP BY x.id
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("contract",contractId);cmd.Parameters.AddWithValue("terms",input.Terms.Trim());
                cmd.Parameters.AddWithValue("from",(object?)input.EffectiveFrom??DBNull.Value);cmd.Parameters.AddWithValue("to",(object?)input.EffectiveTo??DBNull.Value);
                cmd.Parameters.AddWithValue("actor",actor);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.NotFound();
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره نسخه تکراری است؛ درخواست را دوباره ارسال کنید."});}
            await Audit(c,tx,tenant,companyId,actor,"CONTRACT_VERSION_CREATED",id,new{contractId},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/contracts/{contractId}/versions/{id}",new{id,status="DRAFT"});
        });
        group.MapPost("/{contractId:guid}/versions/{versionId:guid}/approve",async Task<IResult>(Guid companyId,Guid contractId,Guid versionId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CONTRACT_MANAGE",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                UPDATE business_contract_versions SET status='APPROVED',approved_by=@actor,approved_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND contract_id=@contract AND id=@version AND status='DRAFT'
                RETURNING version_number
                """,c,tx);
            cmd.Parameters.AddWithValue("actor",actor);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            cmd.Parameters.AddWithValue("contract",contractId);cmd.Parameters.AddWithValue("version",versionId);
            var value=await cmd.ExecuteScalarAsync(ct);if(value is null)return Results.Conflict(new{error="نسخه یافت نشد یا قبلاً تأیید شده است."});
            await using(var contract=new NpgsqlCommand("""
                UPDATE business_contracts SET status='ACTIVE',updated_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND id=@id AND status='DRAFT'
                """,c,tx)){contract.Parameters.AddWithValue("t",tenant);contract.Parameters.AddWithValue("c",companyId);contract.Parameters.AddWithValue("id",contractId);await contract.ExecuteNonQueryAsync(ct);}
            await Audit(c,tx,tenant,companyId,actor,"CONTRACT_VERSION_APPROVED",versionId,new{contractId,versionNumber=Convert.ToInt32(value)},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{contractId,versionId,versionNumber=Convert.ToInt32(value),status="APPROVED"});
        });
        group.MapGet("/{contractId:guid}/obligations",async Task<IResult>(Guid companyId,Guid contractId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CONTRACT_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,obligation_code,description,due_date,status,responsible_partner_id,completed_at
                  FROM business_contract_obligations WHERE tenant_id=@t AND company_id=@c AND contract_id=@id
                 ORDER BY due_date,id
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",contractId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),description=r.GetString(2),dueDate=r.GetFieldValue<DateOnly>(3),
                    status=r.GetString(4),responsiblePartnerId=r.IsDBNull(5)?(Guid?)null:r.GetGuid(5),completedAt=r.IsDBNull(6)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(6)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        group.MapPost("/{contractId:guid}/obligations",async Task<IResult>(Guid companyId,Guid contractId,CreateContractObligation input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var code=input.Code?.Trim();var description=input.Description?.Trim();
            if(string.IsNullOrWhiteSpace(code)||code.Length>40||string.IsNullOrWhiteSpace(description)||description.Length>500)return Results.BadRequest(new{error="کد و شرح تعهد معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CONTRACT_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO business_contract_obligations(id,tenant_id,company_id,contract_id,obligation_code,description,due_date,responsible_partner_id,created_by)
                    VALUES(@id,@t,@c,@contract,@code,@description,@due,@partner,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("contract",contractId);cmd.Parameters.AddWithValue("code",code!);cmd.Parameters.AddWithValue("description",description!);
                cmd.Parameters.AddWithValue("due",input.DueDate);cmd.Parameters.AddWithValue("partner",(object?)input.ResponsiblePartnerId??DBNull.Value);
                cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد تعهد در این قرارداد تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["قرارداد و مسئول تعهد باید متعلق به همین شرکت باشند."]}});}
            await Audit(c,tx,tenant,companyId,actor,"CONTRACT_OBLIGATION_CREATED",id,new{contractId,code,dueDate=input.DueDate},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/contracts/{contractId}/obligations/{id}",new{id,code,status="OPEN"});
        });
    }
    private static readonly string[] Types=["GENERAL","SALES","PURCHASE","SERVICE","EMPLOYMENT","LEASE","PROJECT","NDA","OTHER"];
    private static string? Normalize(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant();
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,'BUSINESS_CONTRACT',@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);
        cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateContract(string? ContractNumber,string? Title,Guid PartnerId,string? Type,DateOnly? StartDate,DateOnly? EndDate,string? CurrencyCode,Guid? OwnerId);
public sealed record CreateContractVersion(string Terms,DateOnly? EffectiveFrom,DateOnly? EffectiveTo);
public sealed record CreateContractObligation(string? Code,string? Description,DateOnly DueDate,Guid? ResponsiblePartnerId);
