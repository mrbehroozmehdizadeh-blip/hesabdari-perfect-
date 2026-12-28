using System.Security.Claims;
using System.Text.Json;
using Npgsql;

public static class AnalyticsKpiAlertEndpoints
{
    public static void Map(WebApplication app)
    {
        var group=app.MapGroup("/api/companies/{companyId:guid}/analytics/kpi-alerts").RequireAuthorization();
        group.MapGet("/rules/{kpiId:guid}",async Task<IResult>(Guid companyId,Guid kpiId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_ALERT_READ",ct))return Results.Forbid();
            Guid sourceReportId;
            await using(var source=new NpgsqlCommand("SELECT report_id FROM analytics_kpi_definitions WHERE tenant_id=@t AND company_id=@c AND id=@k",c,tx)){
                source.Parameters.AddWithValue("t",tenant);source.Parameters.AddWithValue("c",companyId);source.Parameters.AddWithValue("k",kpiId);
                var value=await source.ExecuteScalarAsync(ct);if(value is not Guid id)return Results.NotFound();sourceReportId=id;
            }
            if(!await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,sourceReportId,ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,rule_code,rule_name,operator_code,threshold_value,severity,is_active,created_at
                 FROM analytics_kpi_alert_rules WHERE tenant_id=@t AND company_id=@c AND kpi_id=@k ORDER BY rule_code
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("k",kpiId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),operatorCode=r.GetString(3),
                    threshold=r.GetDecimal(4),severity=r.GetString(5),isActive=r.GetBoolean(6),createdAt=r.GetFieldValue<DateTimeOffset>(7)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        group.MapPost("/rules/{kpiId:guid}",async Task<IResult>(Guid companyId,Guid kpiId,CreateKpiAlertRule input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var code=input.Code?.Trim().ToUpperInvariant();var name=input.Name?.Trim();
            var op=input.OperatorCode?.Trim().ToUpperInvariant();var severity=input.Severity?.Trim().ToUpperInvariant()??"WARNING";
            if(string.IsNullOrWhiteSpace(code)||!System.Text.RegularExpressions.Regex.IsMatch(code,"^[A-Z][A-Z0-9_]{1,59}$")||
               string.IsNullOrWhiteSpace(name)||name.Length>200||op is not("ABOVE" or "BELOW")||
               severity is not("INFO" or "WARNING" or "CRITICAL"))
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"rule",["قاعده هشدار معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_ALERT_MANAGE",ct))return Results.Forbid();
            Guid sourceReportId;
            await using(var kpi=new NpgsqlCommand("SELECT report_id FROM analytics_kpi_definitions WHERE tenant_id=@t AND company_id=@c AND id=@k AND status='ACTIVE'",c,tx)){
                kpi.Parameters.AddWithValue("t",tenant);kpi.Parameters.AddWithValue("c",companyId);kpi.Parameters.AddWithValue("k",kpiId);
                var value=await kpi.ExecuteScalarAsync(ct);if(value is not Guid reportIdValue)return Results.NotFound();sourceReportId=reportIdValue;
            }
            if(!await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,sourceReportId,ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO analytics_kpi_alert_rules(id,tenant_id,company_id,kpi_id,rule_code,rule_name,operator_code,threshold_value,severity,created_by)
                    VALUES(@id,@t,@c,@k,@code,@name,@operator,@threshold,@severity,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("k",kpiId);cmd.Parameters.AddWithValue("code",code);cmd.Parameters.AddWithValue("name",name);
                cmd.Parameters.AddWithValue("operator",op!);cmd.Parameters.AddWithValue("threshold",input.ThresholdValue);
                cmd.Parameters.AddWithValue("severity",severity);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد قاعده برای این شاخص تکراری است."});}
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_ALERT_RULE_CREATED",id,new{kpiId,code,op,input.ThresholdValue,severity},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/kpi-alerts/rules/{kpiId}",new{id,kpiId,code,operatorCode=op,threshold=input.ThresholdValue,severity});
        });
        group.MapGet("/events",async Task<IResult>(Guid companyId,string? status,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var state=string.IsNullOrWhiteSpace(status)?null:status.Trim().ToUpperInvariant();
            if(state is not null&&!new[]{"OPEN","ACKNOWLEDGED","CLOSED"}.Contains(state))return Results.BadRequest(new{error="وضعیت هشدار معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_ALERT_READ",ct))return Results.Forbid();
            var canConfidential=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CONFIDENTIAL_READ",ct);
            var canRestricted=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RESTRICTED_READ",ct);
            var canInventory=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct);
            var canPayroll=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PAYROLL_READ",ct);
            var canInvoices=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct);
            await using var cmd=new NpgsqlCommand("""
                SELECT e.id,e.kpi_id,k.kpi_code,k.kpi_name,r.rule_code,e.observed_value,e.threshold_value,e.severity,e.status,e.triggered_at,
                       e.acknowledged_at,e.closed_at
                 FROM analytics_kpi_alert_events e
                 JOIN analytics_kpi_definitions k ON k.tenant_id=e.tenant_id AND k.company_id=e.company_id AND k.id=e.kpi_id
                 JOIN analytics_kpi_alert_rules r ON r.tenant_id=e.tenant_id AND r.company_id=e.company_id AND r.id=e.rule_id
                 JOIN analytics_report_definitions d ON d.tenant_id=k.tenant_id AND d.company_id=k.company_id AND d.id=k.report_id
                 JOIN analytics_report_versions v ON v.tenant_id=k.tenant_id AND v.company_id=k.company_id AND v.id=k.report_version_id
                 WHERE e.tenant_id=@t AND e.company_id=@c AND (@status IS NULL OR e.status=@status)
                   AND (d.sensitivity IN ('PUBLIC','INTERNAL') OR (d.sensitivity='CONFIDENTIAL' AND @confidential)
                        OR (d.sensitivity='RESTRICTED' AND @restricted))
                   AND (@inventory OR v.query_spec->>'source' IS DISTINCT FROM 'inventory_movements')
                   AND (@payroll OR v.query_spec->>'source' IS DISTINCT FROM 'payroll_summary')
                   AND (@invoices OR v.query_spec->>'source' IS DISTINCT FROM 'invoice_aging')
                 ORDER BY e.triggered_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.Add("status",NpgsqlTypes.NpgsqlDbType.Varchar).Value=(object?)state??DBNull.Value;
            cmd.Parameters.AddWithValue("confidential",canConfidential);cmd.Parameters.AddWithValue("restricted",canRestricted);
            cmd.Parameters.AddWithValue("inventory",canInventory);
            cmd.Parameters.AddWithValue("payroll",canPayroll);
            cmd.Parameters.AddWithValue("invoices",canInvoices);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),kpiId=r.GetGuid(1),kpiCode=r.GetString(2),kpiName=r.GetString(3),
                    ruleCode=r.GetString(4),observedValue=r.GetDecimal(5),thresholdValue=r.GetDecimal(6),severity=r.GetString(7),status=r.GetString(8),
                    triggeredAt=r.GetFieldValue<DateTimeOffset>(9),acknowledgedAt=r.IsDBNull(10)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(10),
                    closedAt=r.IsDBNull(11)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(11)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        group.MapPost("/events/{alertId:guid}/acknowledge",async Task<IResult>(Guid companyId,Guid alertId,AlertTransitionInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>
            await Transition(companyId,alertId,"ACKNOWLEDGED",input.Note,user,ds,ct));
        group.MapPost("/events/{alertId:guid}/close",async Task<IResult>(Guid companyId,Guid alertId,AlertTransitionInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>
            await Transition(companyId,alertId,"CLOSED",input.Note,user,ds,ct));
    }
    private static async Task<IResult> Transition(Guid companyId,Guid alertId,string target,string? note,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct){
        if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
        if((note?.Length??0)>1000)return Results.BadRequest(new{error="یادداشت بیش از حد مجاز است."});
        await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
        if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_ALERT_MANAGE",ct))return Results.Forbid();
        string current;Guid sourceReportId;
        await using(var read=new NpgsqlCommand("""
            SELECT e.status,k.report_id FROM analytics_kpi_alert_events e
            JOIN analytics_kpi_definitions k ON k.tenant_id=e.tenant_id AND k.company_id=e.company_id AND k.id=e.kpi_id
            WHERE e.tenant_id=@t AND e.company_id=@c AND e.id=@id FOR UPDATE OF e
            """,c,tx)){
            read.Parameters.AddWithValue("t",tenant);read.Parameters.AddWithValue("c",companyId);read.Parameters.AddWithValue("id",alertId);
            await using var reader=await read.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))return Results.NotFound();
            current=reader.GetString(0);sourceReportId=reader.GetGuid(1);await reader.CloseAsync();
        }
        if(!await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,sourceReportId,ct))return Results.Forbid();
        if((target=="ACKNOWLEDGED"&&current!="OPEN")||(target=="CLOSED"&&current!="ACKNOWLEDGED"))
            return Results.Conflict(new{error="تغییر وضعیت هشدار با چرخه مجاز سازگار نیست."});
        await using(var update=new NpgsqlCommand(target=="ACKNOWLEDGED"?
            "UPDATE analytics_kpi_alert_events SET status='ACKNOWLEDGED',acknowledged_by=@actor,acknowledged_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id":
            "UPDATE analytics_kpi_alert_events SET status='CLOSED',closed_by=@actor,closed_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx)){
            update.Parameters.AddWithValue("actor",actor);update.Parameters.AddWithValue("t",tenant);update.Parameters.AddWithValue("c",companyId);update.Parameters.AddWithValue("id",alertId);
            await update.ExecuteNonQueryAsync(ct);
        }
        await using(var history=new NpgsqlCommand("""
            INSERT INTO analytics_kpi_alert_history(tenant_id,company_id,alert_event_id,from_status,to_status,note,changed_by)
            VALUES(@t,@c,@id,@from,@to,@note,@actor)
            """,c,tx)){
            history.Parameters.AddWithValue("t",tenant);history.Parameters.AddWithValue("c",companyId);history.Parameters.AddWithValue("id",alertId);
            history.Parameters.AddWithValue("from",current);history.Parameters.AddWithValue("to",target);history.Parameters.AddWithValue("note",note?.Trim()??"");
            history.Parameters.AddWithValue("actor",actor);await history.ExecuteNonQueryAsync(ct);
        }
        await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_ALERT_"+target,alertId,new{from=current,to=target,note},ct);
        await tx.CommitAsync(ct);return Results.Ok(new{alertId,status=target});
    }
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@actor,@type,'ANALYTICS_KPI_ALERT',@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("actor",actor);
        cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateKpiAlertRule(string? Code,string? Name,string? OperatorCode,decimal ThresholdValue,string? Severity);
public sealed record AlertTransitionInput(string? Note);
