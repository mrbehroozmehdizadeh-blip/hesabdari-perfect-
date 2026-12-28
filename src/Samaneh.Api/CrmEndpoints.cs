using System.Security.Claims;
using Npgsql;

public static class CrmEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/crm").RequireAuthorization();

        group.MapGet("/stages", async Task<IResult> (Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            await using var c = await ds.OpenConnectionAsync(ct); await using var tx = await c.BeginTransactionAsync(ct); await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "CRM_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT id,stage_code,stage_name,sort_order,probability,is_won,is_lost
                  FROM crm_pipeline_stages WHERE tenant_id=@t AND company_id=@c AND is_active
                 ORDER BY sort_order,id
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            var rows = new List<object>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) rows.Add(new { id=r.GetGuid(0), code=r.GetString(1), name=r.GetString(2), order=r.GetInt16(3), probability=r.GetInt16(4), isWon=r.GetBoolean(5), isLost=r.GetBoolean(6) });
            await tx.CommitAsync(ct); return Results.Ok(rows);
        });

        group.MapGet("/leads", async Task<IResult> (Guid companyId, string? status, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var normalized = Normalize(status);
            if (normalized is not null && !new[] { "NEW", "QUALIFIED", "CONVERTED", "DISQUALIFIED" }.Contains(normalized)) return Results.BadRequest(new { error="وضعیت سرنخ معتبر نیست." });
            await using var c = await ds.OpenConnectionAsync(ct); await using var tx = await c.BeginTransactionAsync(ct); await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "CRM_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT l.id,l.lead_code,l.title,l.organization_name,l.contact_name,l.email,l.phone,l.source,l.status,
                       l.stage_id,s.stage_name,l.partner_id,l.estimated_value::text,l.currency_code,l.assigned_to,l.created_at,l.updated_at
                  FROM crm_leads l JOIN crm_pipeline_stages s ON s.tenant_id=l.tenant_id AND s.company_id=l.company_id AND s.id=l.stage_id
                 WHERE l.tenant_id=@t AND l.company_id=@c AND (@status IS NULL OR l.status=@status)
                 ORDER BY l.updated_at DESC,l.id LIMIT 500
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId); cmd.Parameters.AddWithValue("status",(object?)normalized??DBNull.Value);
            var rows = new List<object>();
            await using (var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct)) rows.Add(new { id=r.GetGuid(0),code=r.GetString(1),title=r.GetString(2),organization=r.IsDBNull(3)?null:r.GetString(3),
                    contactName=r.IsDBNull(4)?null:r.GetString(4),email=r.IsDBNull(5)?null:r.GetString(5),phone=r.IsDBNull(6)?null:r.GetString(6),
                    source=r.GetString(7),status=r.GetString(8),stageId=r.GetGuid(9),stageName=r.GetString(10),partnerId=r.IsDBNull(11)?(Guid?)null:r.GetGuid(11),
                    estimatedValue=r.IsDBNull(12)?null:r.GetString(12),currencyCode=r.IsDBNull(13)?null:r.GetString(13),
                    assignedTo=r.IsDBNull(14)?(Guid?)null:r.GetGuid(14),createdAt=r.GetFieldValue<DateTimeOffset>(15),updatedAt=r.GetFieldValue<DateTimeOffset>(16) });
            await tx.CommitAsync(ct); return Results.Ok(rows);
        });

        group.MapPost("/leads", async Task<IResult> (Guid companyId, CreateCrmLead input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var code=input.Code?.Trim(); var title=input.Title?.Trim(); var source=Normalize(input.Source)??"OTHER";
            var email=input.Email?.Trim(); var currency=Normalize(input.CurrencyCode);
            if (string.IsNullOrWhiteSpace(code)||code.Length>40||string.IsNullOrWhiteSpace(title)||title.Length>200||
                !new[]{"OTHER","WEBSITE","REFERRAL","CAMPAIGN","EVENT","COLD_CALL","PARTNER"}.Contains(source)||
                input.EstimatedValue<0||(input.EstimatedValue is not null && (currency is null || currency.Length!=3))||
                (email is not null && (email.Length>254||!email.Contains('@')))||input.Notes?.Length>2000)
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"lead",["اطلاعات سرنخ معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct); await using var tx=await c.BeginTransactionAsync(ct); await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_MANAGE",ct)) return Results.Forbid();
            var id=Guid.NewGuid();
            try {
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO crm_leads(id,tenant_id,company_id,lead_code,title,organization_name,contact_name,email,phone,source,stage_id,estimated_value,currency_code,assigned_to,notes,created_by)
                    VALUES(@id,@t,@c,@code,@title,@org,@contact,@email,@phone,@source,@stage,@value,@currency,@assigned,@notes,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("code",code!);cmd.Parameters.AddWithValue("title",title!);
                Add(cmd,"org",input.OrganizationName);Add(cmd,"contact",input.ContactName);Add(cmd,"email",email);Add(cmd,"phone",input.Phone);
                cmd.Parameters.AddWithValue("source",source);cmd.Parameters.AddWithValue("stage",input.StageId);
                cmd.Parameters.AddWithValue("value",(object?)input.EstimatedValue??DBNull.Value);cmd.Parameters.AddWithValue("currency",(object?)currency??DBNull.Value);
                cmd.Parameters.AddWithValue("assigned",(object?)input.AssignedTo??DBNull.Value);cmd.Parameters.AddWithValue("notes",input.Notes?.Trim()??"");cmd.Parameters.AddWithValue("actor",actor);
                await cmd.ExecuteNonQueryAsync(ct);
            } catch(PostgresException ex) when(ex.SqlState==PostgresErrorCodes.UniqueViolation) { return Results.Conflict(new{error="کد سرنخ در این شرکت تکراری است."}); }
              catch(PostgresException ex) when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation) { return Results.ValidationProblem(new Dictionary<string,string[]>{{"stageId",["مرحله فروش باید متعلق به همین شرکت باشد."]}}); }
            await Audit(c,tx,tenant,companyId,actor,"CRM_LEAD_CREATED","CRM_LEAD",id,new{code,title,source},ct);
            await tx.CommitAsync(ct); return Results.Created($"/api/companies/{companyId}/crm/leads/{id}",new{id,code,title,status="NEW",stageId=input.StageId});
        });

        group.MapPost("/leads/{leadId:guid}/convert", async Task<IResult> (Guid companyId, Guid leadId, ConvertCrmLead input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_MANAGE",ct))return Results.Forbid();
            await using var partner=new NpgsqlCommand("SELECT 1 FROM business_partners WHERE tenant_id=@t AND company_id=@c AND id=@p AND is_active AND partner_type IN('CUSTOMER','BOTH') FOR KEY SHARE",c,tx);
            partner.Parameters.AddWithValue("t",tenant);partner.Parameters.AddWithValue("c",companyId);partner.Parameters.AddWithValue("p",input.PartnerId);
            if(await partner.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"partnerId",["باید مشتری فعال موجود در همین شرکت انتخاب شود؛ CRM مشتری تکراری نمی‌سازد."]}});
            await using var cmd=new NpgsqlCommand("""
                UPDATE crm_leads SET partner_id=@partner,status='CONVERTED',updated_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND id=@id AND status IN('NEW','QUALIFIED')
                   AND (partner_id IS NULL OR partner_id=@partner)
                RETURNING lead_code,title
                """,c,tx);
            cmd.Parameters.AddWithValue("partner",input.PartnerId);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",leadId);
            await using var r=await cmd.ExecuteReaderAsync(ct);
            if(!await r.ReadAsync(ct)) {
                await r.DisposeAsync();
                await using var existing=new NpgsqlCommand("SELECT partner_id,status FROM crm_leads WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx);
                existing.Parameters.AddWithValue("t",tenant);existing.Parameters.AddWithValue("c",companyId);existing.Parameters.AddWithValue("id",leadId);
                await using var er=await existing.ExecuteReaderAsync(ct);
                if(!await er.ReadAsync(ct))return Results.NotFound();
                var same=!er.IsDBNull(0)&&er.GetGuid(0)==input.PartnerId&&er.GetString(1)=="CONVERTED";
                if(same){await tx.CommitAsync(ct);return Results.Ok(new{leadId,partnerId=input.PartnerId,status="CONVERTED",idempotent=true});}
                return Results.Conflict(new{error="سرنخ قبلاً تبدیل شده یا وضعیت آن اجازه تبدیل نمی‌دهد."});
            }
            var leadCode=r.GetString(0);var leadTitle=r.GetString(1);await r.CloseAsync();
            await Audit(c,tx,tenant,companyId,actor,"CRM_LEAD_CONVERTED","CRM_LEAD",leadId,new{partnerId=input.PartnerId,leadCode},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{leadId,partnerId=input.PartnerId,leadTitle,status="CONVERTED",idempotent=false});
        });

        group.MapGet("/opportunities", async Task<IResult> (Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT o.id,o.opportunity_code,o.title,o.partner_id,p.display_name,o.lead_id,o.stage_id,s.stage_name,
                       o.estimated_value::text,o.currency_code,o.expected_close_date,o.owner_id,o.created_at
                  FROM crm_opportunities o JOIN business_partners p ON p.tenant_id=o.tenant_id AND p.company_id=o.company_id AND p.id=o.partner_id
                  JOIN crm_pipeline_stages s ON s.tenant_id=o.tenant_id AND s.company_id=o.company_id AND s.id=o.stage_id
                 WHERE o.tenant_id=@t AND o.company_id=@c ORDER BY o.updated_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),title=r.GetString(2),partnerId=r.GetGuid(3),partnerName=r.GetString(4),
                    leadId=r.IsDBNull(5)?(Guid?)null:r.GetGuid(5),stageId=r.GetGuid(6),stageName=r.GetString(7),estimatedValue=r.GetString(8),
                    currencyCode=r.GetString(9),expectedCloseDate=r.IsDBNull(10)?(DateOnly?)null:r.GetFieldValue<DateOnly>(10),
                    ownerId=r.IsDBNull(11)?(Guid?)null:r.GetGuid(11),createdAt=r.GetFieldValue<DateTimeOffset>(12)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });

        group.MapPost("/opportunities", async Task<IResult> (Guid companyId, CreateCrmOpportunity input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var code=input.Code?.Trim();var title=input.Title?.Trim();var currency=Normalize(input.CurrencyCode);
            if(string.IsNullOrWhiteSpace(code)||code.Length>40||string.IsNullOrWhiteSpace(title)||title.Length>200||
                currency is null||currency.Length!=3||input.EstimatedValue<0||input.Notes?.Length>2000)
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"opportunity",["اطلاعات فرصت فروش معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_MANAGE",ct))return Results.Forbid();
            await using(var partner=new NpgsqlCommand("SELECT 1 FROM business_partners WHERE tenant_id=@t AND company_id=@c AND id=@p AND is_active AND partner_type IN('CUSTOMER','BOTH')",c,tx)){
                partner.Parameters.AddWithValue("t",tenant);partner.Parameters.AddWithValue("c",companyId);partner.Parameters.AddWithValue("p",input.PartnerId);
                if(await partner.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"partnerId",["مشتری فعال همین شرکت انتخاب شود."]}});
            }
            if(input.LeadId is Guid leadId) {
                await using var leadCheck=new NpgsqlCommand("SELECT 1 FROM crm_leads WHERE tenant_id=@t AND company_id=@c AND id=@lead AND partner_id=@partner AND status='CONVERTED'",c,tx);
                leadCheck.Parameters.AddWithValue("t",tenant);leadCheck.Parameters.AddWithValue("c",companyId);leadCheck.Parameters.AddWithValue("lead",leadId);leadCheck.Parameters.AddWithValue("partner",input.PartnerId);
                if(await leadCheck.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"leadId",["سرنخ باید قبلاً به همین مشتری تبدیل شده باشد."]}});
            }
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO crm_opportunities(id,tenant_id,company_id,opportunity_code,title,partner_id,lead_id,stage_id,estimated_value,currency_code,expected_close_date,owner_id,notes,created_by)
                    VALUES(@id,@t,@c,@code,@title,@partner,@lead,@stage,@value,@currency,@close,@owner,@notes,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("code",code!);cmd.Parameters.AddWithValue("title",title!);cmd.Parameters.AddWithValue("partner",input.PartnerId);
                cmd.Parameters.AddWithValue("lead",(object?)input.LeadId??DBNull.Value);cmd.Parameters.AddWithValue("stage",input.StageId);
                cmd.Parameters.AddWithValue("value",input.EstimatedValue);cmd.Parameters.AddWithValue("currency",currency!);
                cmd.Parameters.AddWithValue("close",(object?)input.ExpectedCloseDate??DBNull.Value);cmd.Parameters.AddWithValue("owner",(object?)input.OwnerId??DBNull.Value);
                cmd.Parameters.AddWithValue("notes",input.Notes?.Trim()??"");cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد فرصت در این شرکت تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["طرف حساب، سرنخ و مرحله باید متعلق به همین شرکت باشند."]}});}
            await Audit(c,tx,tenant,companyId,actor,"CRM_OPPORTUNITY_CREATED","CRM_OPPORTUNITY",id,new{code,title,input.PartnerId,input.LeadId,input.StageId,currency},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/crm/opportunities/{id}",new{id,code,title,partnerId=input.PartnerId,stageId=input.StageId});
        });

        group.MapPost("/activities", async Task<IResult> (Guid companyId, CreateCrmActivity input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var kind=Normalize(input.Type);var subject=input.Subject?.Trim();
            if(kind is null||!new[]{"CALL","EMAIL","MEETING","TASK","NOTE"}.Contains(kind)||string.IsNullOrWhiteSpace(subject)||subject.Length>200||
                input.Description?.Length>2000||new[]{input.PartnerId,input.LeadId,input.OpportunityId}.Count(x=>x is not null)==0)
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"activity",["نوع، موضوع و حداقل یک پیوند معتبر برای فعالیت لازم است."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO crm_activities(id,tenant_id,company_id,activity_type,subject,description,due_at,partner_id,lead_id,opportunity_id,assigned_to,created_by)
                    VALUES(@id,@t,@c,@type,@subject,@description,@due,@partner,@lead,@opp,@assigned,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("type",kind);cmd.Parameters.AddWithValue("subject",subject!);cmd.Parameters.AddWithValue("description",input.Description?.Trim()??"");
                cmd.Parameters.AddWithValue("due",(object?)input.DueAt??DBNull.Value);cmd.Parameters.AddWithValue("partner",(object?)input.PartnerId??DBNull.Value);
                cmd.Parameters.AddWithValue("lead",(object?)input.LeadId??DBNull.Value);cmd.Parameters.AddWithValue("opp",(object?)input.OpportunityId??DBNull.Value);
                cmd.Parameters.AddWithValue("assigned",(object?)input.AssignedTo??DBNull.Value);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"links",["تمام پیوندها باید به اطلاعات همین شرکت اشاره کنند."]}});}
            await Audit(c,tx,tenant,companyId,actor,"CRM_ACTIVITY_CREATED","CRM_ACTIVITY",id,new{kind,subject,input.PartnerId,input.LeadId,input.OpportunityId},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/crm/activities/{id}",new{id,type=kind,subject});
        });
    }

    private static string? Normalize(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant();
    private static void Add(NpgsqlCommand c,string name,string? value)=>c.Parameters.AddWithValue(name,(object?)value?.Trim()??DBNull.Value);
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);
        cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateCrmLead(string? Code,string? Title,string? OrganizationName,string? ContactName,string? Email,string? Phone,string? Source,Guid StageId,decimal? EstimatedValue,string? CurrencyCode,Guid? AssignedTo,string? Notes);
public sealed record ConvertCrmLead(Guid PartnerId);
public sealed record CreateCrmOpportunity(string? Code,string? Title,Guid PartnerId,Guid? LeadId,Guid StageId,decimal EstimatedValue,string? CurrencyCode,DateOnly? ExpectedCloseDate,Guid? OwnerId,string? Notes);
public sealed record CreateCrmActivity(string? Type,string? Subject,string? Description,DateTimeOffset? DueAt,Guid? PartnerId,Guid? LeadId,Guid? OpportunityId,Guid? AssignedTo);
