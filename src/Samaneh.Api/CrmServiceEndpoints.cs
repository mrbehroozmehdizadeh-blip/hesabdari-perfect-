using System.Security.Claims;
using Npgsql;

public static class CrmServiceEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/crm/service-cases").RequireAuthorization();

        group.MapGet("/", async Task<IResult> (Guid companyId, string? status, string? priority, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var state = Normalize(status); var level = Normalize(priority);
            if ((state is not null && !States.Contains(state)) || (level is not null && !Priorities.Contains(level)))
                return Results.BadRequest(new { error = "فیلتر وضعیت یا اولویت معتبر نیست." });
            await using var c = await ds.OpenConnectionAsync(ct); await using var tx = await c.BeginTransactionAsync(ct); await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "CRM_SERVICE_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT s.id,s.case_number,s.partner_id,p.display_name,s.subject,s.category,s.priority,s.status,
                       s.source,s.opened_at,s.first_response_due_at,s.resolution_due_at,s.first_response_at,
                       s.resolved_at,s.assigned_to,s.created_at,s.updated_at
                  FROM crm_service_cases s
                  JOIN business_partners p ON p.tenant_id=s.tenant_id AND p.company_id=s.company_id AND p.id=s.partner_id
                 WHERE s.tenant_id=@t AND s.company_id=@c
                   AND (@status IS NULL OR s.status=@status) AND (@priority IS NULL OR s.priority=@priority)
                 ORDER BY CASE s.priority WHEN 'URGENT' THEN 1 WHEN 'HIGH' THEN 2 WHEN 'NORMAL' THEN 3 ELSE 4 END,
                          s.resolution_due_at,s.created_at DESC LIMIT 500
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            cmd.Parameters.AddWithValue("status", (object?)state ?? DBNull.Value); cmd.Parameters.AddWithValue("priority", (object?)level ?? DBNull.Value);
            var rows = new List<object>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) rows.Add(new { id=r.GetGuid(0),caseNumber=r.GetString(1),partnerId=r.GetGuid(2),partnerName=r.GetString(3),
                    subject=r.GetString(4),category=r.GetString(5),priority=r.GetString(6),status=r.GetString(7),source=r.GetString(8),
                    openedAt=r.GetFieldValue<DateTimeOffset>(9),firstResponseDueAt=r.GetFieldValue<DateTimeOffset>(10),
                    resolutionDueAt=r.GetFieldValue<DateTimeOffset>(11),firstResponseAt=r.IsDBNull(12)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(12),
                    resolvedAt=r.IsDBNull(13)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(13),
                    assignedTo=r.IsDBNull(14)?(Guid?)null:r.GetGuid(14),createdAt=r.GetFieldValue<DateTimeOffset>(15),updatedAt=r.GetFieldValue<DateTimeOffset>(16) });
            await tx.CommitAsync(ct); return Results.Ok(rows);
        });

        group.MapPost("/", async Task<IResult> (Guid companyId, CreateCrmServiceCase input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var number=input.CaseNumber?.Trim(); var subject=input.Subject?.Trim(); var priority=Normalize(input.Priority)??"NORMAL";
            var source=Normalize(input.Source)??"OTHER"; var category=input.Category?.Trim()??"GENERAL";
            if (string.IsNullOrWhiteSpace(number)||number.Length>40||string.IsNullOrWhiteSpace(subject)||subject.Length>200||
                input.Description?.Length>4000||category.Length is <1 or >60||!Priorities.Contains(priority)||
                !new[]{"OTHER","PHONE","EMAIL","PORTAL","IN_PERSON","CRM"}.Contains(source))
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"case",["اطلاعات درخواست خدمات معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct); await using var tx=await c.BeginTransactionAsync(ct); await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_SERVICE_MANAGE",ct))return Results.Forbid();
            await using(var partner=new NpgsqlCommand("SELECT 1 FROM business_partners WHERE tenant_id=@t AND company_id=@c AND id=@p AND is_active AND partner_type IN('CUSTOMER','BOTH')",c,tx)){
                partner.Parameters.AddWithValue("t",tenant);partner.Parameters.AddWithValue("c",companyId);partner.Parameters.AddWithValue("p",input.PartnerId);
                if(await partner.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"partnerId",["مشتری فعال همین شرکت باید انتخاب شود."]}});
            }
            await using var sla=new NpgsqlCommand("""
                SELECT id,first_response_minutes,resolution_minutes FROM crm_service_sla_policies
                 WHERE tenant_id=@t AND company_id=@c AND priority=@priority AND is_active
                """,c,tx);
            sla.Parameters.AddWithValue("t",tenant);sla.Parameters.AddWithValue("c",companyId);sla.Parameters.AddWithValue("priority",priority);
            Guid policyId; int responseMinutes; int resolutionMinutes;
            await using(var sr=await sla.ExecuteReaderAsync(ct)){
                if(!await sr.ReadAsync(ct))return Results.Problem("سیاست سطح خدمت برای اولویت انتخابی تعریف نشده است.",statusCode:409);
                policyId=sr.GetGuid(0);responseMinutes=sr.GetInt32(1);resolutionMinutes=sr.GetInt32(2);
            }
            var id=Guid.NewGuid(); var now=DateTimeOffset.UtcNow;
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO crm_service_cases(id,tenant_id,company_id,case_number,partner_id,subject,description,category,priority,status,source,
                      sla_policy_id,opened_at,first_response_due_at,resolution_due_at,assigned_to,created_by)
                    VALUES(@id,@t,@c,@number,@partner,@subject,@description,@category,@priority,'NEW',@source,
                      @sla,@opened,@response_due,@resolution_due,@assigned,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("number",number);cmd.Parameters.AddWithValue("partner",input.PartnerId);cmd.Parameters.AddWithValue("subject",subject);
                cmd.Parameters.AddWithValue("description",input.Description?.Trim()??"");cmd.Parameters.AddWithValue("category",category);
                cmd.Parameters.AddWithValue("priority",priority);cmd.Parameters.AddWithValue("source",source);cmd.Parameters.AddWithValue("sla",policyId);
                cmd.Parameters.AddWithValue("opened",now);cmd.Parameters.AddWithValue("response_due",now.AddMinutes(responseMinutes));
                cmd.Parameters.AddWithValue("resolution_due",now.AddMinutes(resolutionMinutes));cmd.Parameters.AddWithValue("assigned",(object?)input.AssignedTo??DBNull.Value);
                cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره درخواست در این شرکت تکراری است."});}
            await using(var history=new NpgsqlCommand("""
                INSERT INTO crm_service_case_history(tenant_id,company_id,case_id,from_status,to_status,note,changed_by)
                VALUES(@t,@c,@id,NULL,'NEW','ثبت اولیه درخواست',@actor)
                """,c,tx)){
                history.Parameters.AddWithValue("t",tenant);history.Parameters.AddWithValue("c",companyId);history.Parameters.AddWithValue("id",id);history.Parameters.AddWithValue("actor",actor);
                await history.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"CRM_SERVICE_CASE_CREATED","CRM_SERVICE_CASE",id,new{number,subject,priority,source,input.PartnerId},ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/companies/{companyId}/crm/service-cases/{id}",new{id,caseNumber=number,subject,priority,status="NEW",firstResponseDueAt=now.AddMinutes(responseMinutes),resolutionDueAt=now.AddMinutes(resolutionMinutes)});
        });

        group.MapPost("/{caseId:guid}/transition", async Task<IResult> (Guid companyId, Guid caseId, TransitionCrmServiceCase input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var next=Normalize(input.Status);var note=input.Note?.Trim()??"";
            if(next is null||!States.Contains(next)||note.Length>2000)return Results.BadRequest(new{error="وضعیت یا یادداشت معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_SERVICE_MANAGE",ct))return Results.Forbid();
            string current;
            await using(var read=new NpgsqlCommand("SELECT status FROM crm_service_cases WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){
                read.Parameters.AddWithValue("t",tenant);read.Parameters.AddWithValue("c",companyId);read.Parameters.AddWithValue("id",caseId);
                var value=await read.ExecuteScalarAsync(ct);if(value is null)return Results.NotFound();current=(string)value;
            }
            var allowed=current switch{
                "NEW"=>new[]{"OPEN","IN_PROGRESS","CLOSED"},
                "OPEN"=>new[]{"IN_PROGRESS","WAITING_CUSTOMER","RESOLVED","CLOSED"},
                "IN_PROGRESS"=>new[]{"WAITING_CUSTOMER","RESOLVED","CLOSED"},
                "WAITING_CUSTOMER"=>new[]{"OPEN","IN_PROGRESS","RESOLVED","CLOSED"},
                "RESOLVED"=>new[]{"CLOSED","OPEN"},
                _=>Array.Empty<string>()
            };
            if(!allowed.Contains(next))return Results.Conflict(new{error="انتقال وضعیت انتخابی از وضعیت فعلی مجاز نیست.",currentStatus=current});
            await using(var update=new NpgsqlCommand("""
                UPDATE crm_service_cases SET status=@next,updated_at=now(),
                  first_response_at=CASE WHEN first_response_at IS NULL AND @next<>'NEW' THEN now() ELSE first_response_at END,
                  resolved_at=CASE WHEN @next='RESOLVED' THEN now() WHEN @next='OPEN' THEN NULL ELSE resolved_at END
                 WHERE tenant_id=@t AND company_id=@c AND id=@id
                """,c,tx)){
                update.Parameters.AddWithValue("next",next);update.Parameters.AddWithValue("t",tenant);update.Parameters.AddWithValue("c",companyId);update.Parameters.AddWithValue("id",caseId);
                await update.ExecuteNonQueryAsync(ct);
            }
            await using(var history=new NpgsqlCommand("""
                INSERT INTO crm_service_case_history(tenant_id,company_id,case_id,from_status,to_status,note,changed_by)
                VALUES(@t,@c,@id,@from,@to,@note,@actor)
                """,c,tx)){
                history.Parameters.AddWithValue("t",tenant);history.Parameters.AddWithValue("c",companyId);history.Parameters.AddWithValue("id",caseId);
                history.Parameters.AddWithValue("from",current);history.Parameters.AddWithValue("to",next);history.Parameters.AddWithValue("note",note);history.Parameters.AddWithValue("actor",actor);
                await history.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"CRM_SERVICE_CASE_STATUS_CHANGED","CRM_SERVICE_CASE",caseId,new{from=current,to=next,note},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{id=caseId,status=next,previousStatus=current});
        });
        group.MapGet("/{caseId:guid}/history", async Task<IResult> (Guid companyId, Guid caseId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CRM_SERVICE_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,from_status,to_status,note,changed_by,changed_at
                  FROM crm_service_case_history
                 WHERE tenant_id=@t AND company_id=@c AND case_id=@id
                 ORDER BY changed_at,id
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",caseId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),fromStatus=r.IsDBNull(1)?null:r.GetString(1),
                    toStatus=r.GetString(2),note=r.GetString(3),changedBy=r.GetGuid(4),changedAt=r.GetFieldValue<DateTimeOffset>(5)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });

    }

    private static readonly string[] States=["NEW","OPEN","IN_PROGRESS","WAITING_CUSTOMER","RESOLVED","CLOSED"];
    private static readonly string[] Priorities=["LOW","NORMAL","HIGH","URGENT"];
    private static string? Normalize(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant();
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);
        cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateCrmServiceCase(string? CaseNumber,Guid PartnerId,string? Subject,string? Description,string? Category,string? Priority,string? Source,Guid? AssignedTo);
public sealed record TransitionCrmServiceCase(string? Status,string? Note);
