using System.Security.Claims;
using System.Text.Json;
using Npgsql;

public static class AnalyticsKpiEndpoints
{
    public static void Map(WebApplication app)
    {
        var group=app.MapGroup("/api/companies/{companyId:guid}/analytics/kpis").RequireAuthorization();
        group.MapGet("/",async Task<IResult>(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_READ",ct))return Results.Forbid();
            var canConfidential=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CONFIDENTIAL_READ",ct);
            var canRestricted=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RESTRICTED_READ",ct);
            var canInventory=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct);
            var canPayroll=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PAYROLL_READ",ct);
            var canInvoices=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct);
            var canTreasury=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_READ",ct);
            var canBank=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_READ",ct);
            await using var cmd=new NpgsqlCommand("""
                SELECT k.id,k.kpi_code,k.kpi_name,k.description,k.report_id,k.report_version_id,k.measure_code,k.unit_code,k.target_value,k.status
                 FROM analytics_kpi_definitions k JOIN analytics_report_definitions d
                  ON d.tenant_id=k.tenant_id AND d.company_id=k.company_id AND d.id=k.report_id
                 JOIN analytics_report_versions v
                  ON v.tenant_id=k.tenant_id AND v.company_id=k.company_id AND v.id=k.report_version_id
                 WHERE k.tenant_id=@t AND k.company_id=@c
                   AND (d.sensitivity IN ('PUBLIC','INTERNAL') OR (d.sensitivity='CONFIDENTIAL' AND @confidential)
                        OR (d.sensitivity='RESTRICTED' AND @restricted))
                   AND (@inventory OR v.query_spec->>'source' IS DISTINCT FROM 'inventory_movements')
                   AND (@payroll OR v.query_spec->>'source' IS DISTINCT FROM 'payroll_summary')
                   AND (@invoices OR v.query_spec->>'source' IS DISTINCT FROM 'invoice_aging')
                   AND (@treasury OR v.query_spec->>'source' IS DISTINCT FROM 'treasury_instruments')
                   AND (@bank OR v.query_spec->>'source' IS DISTINCT FROM 'bank_statement_positions')
                 ORDER BY k.kpi_code
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            cmd.Parameters.AddWithValue("confidential",canConfidential);cmd.Parameters.AddWithValue("restricted",canRestricted);
            cmd.Parameters.AddWithValue("inventory",canInventory);
            cmd.Parameters.AddWithValue("payroll",canPayroll);
            cmd.Parameters.AddWithValue("invoices",canInvoices);
            cmd.Parameters.AddWithValue("treasury",canTreasury);
            cmd.Parameters.AddWithValue("bank",canBank);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),description=r.GetString(3),
                    reportId=r.GetGuid(4),reportVersionId=r.GetGuid(5),measure=r.GetString(6),unit=r.GetString(7),
                    target=r.IsDBNull(8)?(decimal?)null:r.GetDecimal(8),status=r.GetString(9)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        group.MapPost("/",async Task<IResult>(Guid companyId,CreateAnalyticsKpi input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var code=input.Code?.Trim().ToUpperInvariant();var name=input.Name?.Trim();var measure=input.Measure?.Trim();
            var unit=input.Unit?.Trim().ToUpperInvariant()??"CURRENCY";var description=input.Description?.Trim()??"";
            if(string.IsNullOrWhiteSpace(code)||!System.Text.RegularExpressions.Regex.IsMatch(code,"^[A-Z][A-Z0-9_]{1,59}$")||
               string.IsNullOrWhiteSpace(name)||name.Length>200||description.Length>1500||
               measure is not("debit" or "credit" or "net" or "quantity" or "inventory_value" or "gross_earnings" or "employee_deductions" or "income_tax" or "employer_contributions" or "net_pay" or "employee_count" or "invoice_count" or "invoiced_amount" or "settled_amount" or "outstanding_amount" or "overdue_amount" or "instrument_count" or "face_amount" or "allocated_amount" or "unallocated_amount" or "account_count" or "opening_balance" or "closing_balance")||unit is not("CURRENCY" or "COUNT" or "PERCENT" or "DAYS")||
               (measure is "quantity" or "employee_count" or "invoice_count" or "instrument_count" or "account_count" ? unit!="COUNT" : unit!="CURRENCY"))
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"kpi",["تعریف شاخص معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_MANAGE",ct))return Results.Forbid();
            if(!await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,input.ReportId,ct))return Results.Forbid();
            await using(var version=new NpgsqlCommand("""
                SELECT 1 FROM analytics_report_versions v JOIN analytics_report_definitions d
                 ON d.tenant_id=v.tenant_id AND d.company_id=v.company_id AND d.id=v.report_id
                 WHERE v.tenant_id=@t AND v.company_id=@c AND v.report_id=@r AND v.id=@v
                   AND v.status='PUBLISHED' AND d.status='ACTIVE'
                   AND EXISTS(SELECT 1 FROM jsonb_array_elements_text(v.query_spec->'measures') AS m(value) WHERE m.value=@measure)
                """,c,tx)){
                version.Parameters.AddWithValue("t",tenant);version.Parameters.AddWithValue("c",companyId);
                version.Parameters.AddWithValue("r",input.ReportId);version.Parameters.AddWithValue("v",input.ReportVersionId);
                version.Parameters.AddWithValue("measure",measure);
                if(await version.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"reportVersionId",["شاخص باید به نسخه منتشرشده گزارش فعال متصل باشد."]}});
            }
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO analytics_kpi_definitions(id,tenant_id,company_id,kpi_code,kpi_name,description,report_id,report_version_id,
                     measure_code,unit_code,target_value,owner_user_id,created_by)
                    VALUES(@id,@t,@c,@code,@name,@description,@report,@version,@measure,@unit,@target,@actor,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("code",code);cmd.Parameters.AddWithValue("name",name);cmd.Parameters.AddWithValue("description",description);
                cmd.Parameters.AddWithValue("report",input.ReportId);cmd.Parameters.AddWithValue("version",input.ReportVersionId);
                cmd.Parameters.AddWithValue("measure",measure!);cmd.Parameters.AddWithValue("unit",unit);
                cmd.Parameters.AddWithValue("target",(object?)input.TargetValue??DBNull.Value);cmd.Parameters.AddWithValue("actor",actor);
                await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد شاخص در این شرکت تکراری است."});}
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_CREATED","ANALYTICS_KPI",id,new{code,name,measure,unit,input.ReportId,input.ReportVersionId},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/kpis/{id}",new{id,code,name,measure,unit});
        });
        group.MapPost("/{kpiId:guid}/evaluate",async Task<IResult>(Guid companyId,Guid kpiId,EvaluateAnalyticsKpi input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            if(input.PeriodEnd<input.PeriodStart)return Results.BadRequest(new{error="بازه زمانی شاخص معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_MANAGE",ct))return Results.Forbid();
            string measure;Guid sourceReportId;string sourceCode;
            await using(var def=new NpgsqlCommand("""
                SELECT k.measure_code,k.report_id,v.query_spec->>'source'
                  FROM analytics_kpi_definitions k
                  JOIN analytics_report_versions v ON v.tenant_id=k.tenant_id AND v.company_id=k.company_id AND v.id=k.report_version_id
                 WHERE k.tenant_id=@t AND k.company_id=@c AND k.id=@id AND k.status='ACTIVE'
                """,c,tx)){
                def.Parameters.AddWithValue("t",tenant);def.Parameters.AddWithValue("c",companyId);def.Parameters.AddWithValue("id",kpiId);
                await using var reader=await def.ExecuteReaderAsync(ct);
                if(!await reader.ReadAsync(ct))return Results.NotFound();
                measure=reader.GetString(0);sourceReportId=reader.GetGuid(1);sourceCode=reader.GetString(2);await reader.CloseAsync();
            }
            if(!await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,sourceReportId,ct))return Results.Forbid();
            if(!await HasSourcePermission(c,tx,tenant,companyId,actor,sourceCode,ct))return Results.Forbid();
            decimal total=0m;
            await using(var result=new NpgsqlCommand("""
                SELECT x.result_json::text,r.parameters::text FROM analytics_report_runs r
                JOIN analytics_report_run_results x ON x.tenant_id=r.tenant_id AND x.company_id=r.company_id AND x.run_id=r.id
                JOIN analytics_kpi_definitions k ON k.tenant_id=r.tenant_id AND k.company_id=r.company_id
                  AND k.report_id=r.report_id AND k.report_version_id=r.report_version_id
                 WHERE r.tenant_id=@t AND r.company_id=@c AND r.id=@run AND k.id=@kpi AND r.status='SUCCEEDED'
                """,c,tx)){
                result.Parameters.AddWithValue("t",tenant);result.Parameters.AddWithValue("c",companyId);
                result.Parameters.AddWithValue("run",input.ReportRunId);result.Parameters.AddWithValue("kpi",kpiId);
                await using var reader=await result.ExecuteReaderAsync(ct);
                if(!await reader.ReadAsync(ct))return Results.ValidationProblem(new Dictionary<string,string[]>{{"reportRunId",["اجرای موفق و متناظر با نسخه گزارش شاخص یافت نشد."]}});
                var json=reader.GetString(0);var runParameters=reader.GetString(1);await reader.CloseAsync();
                using(var parameters=JsonDocument.Parse(runParameters)){
                    if(!parameters.RootElement.TryGetProperty("asOfDate",out var date)||date.GetString()!=input.PeriodEnd.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture))
                        return Results.ValidationProblem(new Dictionary<string,string[]>{{"periodEnd",["تاریخ پایان دوره شاخص باید با تاریخ مبنای اجرای گزارش برابر باشد."]}});
                }
                using var doc=JsonDocument.Parse(json);
                var includedPayrollPeriods=0;
                foreach(var row in doc.RootElement.EnumerateArray()){
                    if(sourceCode=="payroll_summary"){
                        if(!row.TryGetProperty("periodStart",out var startValue)||!row.TryGetProperty("periodEnd",out var endValue)||
                           !DateOnly.TryParse(startValue.GetString(),System.Globalization.CultureInfo.InvariantCulture,out var rowStart)||
                           !DateOnly.TryParse(endValue.GetString(),System.Globalization.CultureInfo.InvariantCulture,out var rowEnd)||
                           rowStart<input.PeriodStart||rowEnd>input.PeriodEnd)continue;
                        includedPayrollPeriods++;
                    }
                    if(row.TryGetProperty(measure,out var metric)&&metric.TryGetDecimal(out var amount))total+=amount;
                }
                if(sourceCode=="payroll_summary"&&includedPayrollPeriods==0)
                    return Results.ValidationProblem(new Dictionary<string,string[]>{{"periodStart",["در بازه انتخابی، دوره حقوق تأییدشده یا ثبت‌شده‌ای برای شاخص وجود ندارد."]}});
                if(sourceCode=="payroll_summary"&&measure=="employee_count"&&includedPayrollPeriods>1)
                    return Results.ValidationProblem(new Dictionary<string,string[]>{{"periodEnd",["شاخص تعداد کارکنان باید فقط به یک دوره حقوق محدود شود؛ برای چند دوره از سنجه‌های مبلغی استفاده کنید."]}});
            }
            var id=Guid.NewGuid();
            await using(var insert=new NpgsqlCommand("""
                INSERT INTO analytics_kpi_snapshots(id,tenant_id,company_id,kpi_id,report_run_id,period_start,period_end,value,target_value,recorded_by)
                SELECT @id,@t,@c,k.id,@run,@start,@end,@value,k.target_value,@actor
                 FROM analytics_kpi_definitions k WHERE k.tenant_id=@t AND k.company_id=@c AND k.id=@kpi
                ON CONFLICT(tenant_id,company_id,kpi_id,report_run_id) DO NOTHING
                """,c,tx)){
                insert.Parameters.AddWithValue("id",id);insert.Parameters.AddWithValue("t",tenant);insert.Parameters.AddWithValue("c",companyId);
                insert.Parameters.AddWithValue("run",input.ReportRunId);insert.Parameters.AddWithValue("start",input.PeriodStart);
                insert.Parameters.AddWithValue("end",input.PeriodEnd);insert.Parameters.AddWithValue("value",total);
                insert.Parameters.AddWithValue("actor",actor);insert.Parameters.AddWithValue("kpi",kpiId);
                if(await insert.ExecuteNonQueryAsync(ct)==0)return Results.Conflict(new{error="این اجرای گزارش برای شاخص قبلاً ارزیابی شده است."});
            }
            var alertRules=new List<(Guid Id,string Operator,decimal Threshold,string Severity)>();
            await using(var rules=new NpgsqlCommand("SELECT id,operator_code,threshold_value,severity FROM analytics_kpi_alert_rules WHERE tenant_id=@t AND company_id=@c AND kpi_id=@k AND is_active",c,tx)){
                rules.Parameters.AddWithValue("t",tenant);rules.Parameters.AddWithValue("c",companyId);rules.Parameters.AddWithValue("k",kpiId);
                await using var rr=await rules.ExecuteReaderAsync(ct);
                while(await rr.ReadAsync(ct))alertRules.Add((rr.GetGuid(0),rr.GetString(1),rr.GetDecimal(2),rr.GetString(3)));
            }
            foreach(var rule in alertRules){
                var breached=rule.Operator=="ABOVE"?total>rule.Threshold:total<rule.Threshold;
                if(!breached)continue;
                var alertId=Guid.NewGuid();
                await using(var alert=new NpgsqlCommand("""
                    INSERT INTO analytics_kpi_alert_events(id,tenant_id,company_id,rule_id,kpi_id,snapshot_id,observed_value,threshold_value,severity)
                    VALUES(@id,@t,@c,@rule,@kpi,@snapshot,@observed,@threshold,@severity)
                    """,c,tx)){
                    alert.Parameters.AddWithValue("id",alertId);alert.Parameters.AddWithValue("t",tenant);alert.Parameters.AddWithValue("c",companyId);
                    alert.Parameters.AddWithValue("rule",rule.Id);alert.Parameters.AddWithValue("kpi",kpiId);alert.Parameters.AddWithValue("snapshot",id);
                    alert.Parameters.AddWithValue("observed",total);alert.Parameters.AddWithValue("threshold",rule.Threshold);
                    alert.Parameters.AddWithValue("severity",rule.Severity);await alert.ExecuteNonQueryAsync(ct);
                }
                await using(var history=new NpgsqlCommand("""
                    INSERT INTO analytics_kpi_alert_history(tenant_id,company_id,alert_event_id,from_status,to_status,note,changed_by)
                    VALUES(@t,@c,@id,NULL,'OPEN','Threshold breached during KPI evaluation',@actor)
                    """,c,tx)){
                    history.Parameters.AddWithValue("t",tenant);history.Parameters.AddWithValue("c",companyId);
                    history.Parameters.AddWithValue("id",alertId);history.Parameters.AddWithValue("actor",actor);await history.ExecuteNonQueryAsync(ct);
                }
                await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_ALERT_TRIGGERED","ANALYTICS_KPI_ALERT",alertId,new{kpiId,snapshotId=id,ruleId=rule.Id,value=total,threshold=rule.Threshold},ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_EVALUATED","ANALYTICS_KPI_SNAPSHOT",id,new{kpiId,input.ReportRunId,input.PeriodStart,input.PeriodEnd,value=total,alertsTriggered=alertRules.Count(r=>(r.Operator=="ABOVE"?total>r.Threshold:total<r.Threshold))},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/kpis/{kpiId}/snapshots/{id}",new{id,kpiId,value=total,input.PeriodStart,input.PeriodEnd});
        });
        group.MapGet("/{kpiId:guid}/snapshots",async Task<IResult>(Guid companyId,Guid kpiId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_KPI_READ",ct))return Results.Forbid();
            Guid sourceReportId;string sourceCode;
            await using(var source=new NpgsqlCommand("""
                SELECT k.report_id,v.query_spec->>'source'
                  FROM analytics_kpi_definitions k
                  JOIN analytics_report_versions v ON v.tenant_id=k.tenant_id AND v.company_id=k.company_id AND v.id=k.report_version_id
                 WHERE k.tenant_id=@t AND k.company_id=@c AND k.id=@k
                """,c,tx)){
                source.Parameters.AddWithValue("t",tenant);source.Parameters.AddWithValue("c",companyId);source.Parameters.AddWithValue("k",kpiId);
                await using var reader=await source.ExecuteReaderAsync(ct);
                if(!await reader.ReadAsync(ct))return Results.NotFound();
                sourceReportId=reader.GetGuid(0);sourceCode=reader.GetString(1);await reader.CloseAsync();
            }
            if(!await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,sourceReportId,ct))return Results.Forbid();
            if(!await HasSourcePermission(c,tx,tenant,companyId,actor,sourceCode,ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,report_run_id,period_start,period_end,value,target_value,recorded_at
                 FROM analytics_kpi_snapshots WHERE tenant_id=@t AND company_id=@c AND kpi_id=@k ORDER BY period_end DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("k",kpiId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),reportRunId=r.GetGuid(1),periodStart=r.GetDateTime(2),periodEnd=r.GetDateTime(3),
                    value=r.GetDecimal(4),target=r.IsDBNull(5)?(decimal?)null:r.GetDecimal(5),recordedAt=r.GetFieldValue<DateTimeOffset>(6)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
    }
    internal static string? RequiredSourcePermission(string source) => source switch
    {
        "inventory_movements"=>"INVENTORY_READ",
        "payroll_summary"=>"PAYROLL_READ",
        "invoice_aging"=>"INVOICES_READ",
        "treasury_instruments"=>"TREASURY_READ",
        "bank_statement_positions"=>"BANK_READ",
        _=>null
    };
    private static async Task<bool> HasSourcePermission(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string source,CancellationToken ct)
    {
        var permission=RequiredSourcePermission(source);
        return permission is null || await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,permission,ct);
    }
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@actor,@type,@entity,@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("actor",actor);
        cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);
        cmd.Parameters.AddWithValue("payload",JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateAnalyticsKpi(string? Code,string? Name,string? Description,Guid ReportId,Guid ReportVersionId,string? Measure,string? Unit,decimal? TargetValue);
public sealed record EvaluateAnalyticsKpi(Guid ReportRunId,DateOnly PeriodStart,DateOnly PeriodEnd);
