using System.Security.Claims;
using System.Text.Json;
using Npgsql;

public static class AnalyticsDashboardEndpoints
{
    private static readonly HashSet<string> Sensitivities=new(StringComparer.Ordinal){"PUBLIC","INTERNAL","CONFIDENTIAL","RESTRICTED"};
    public static void Map(WebApplication app)
    {
        var group=app.MapGroup("/api/companies/{companyId:guid}/analytics/dashboards").RequireAuthorization();
        group.MapGet("/",async Task<IResult>(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_READ",ct))return Results.Forbid();
            var canConfidential=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CONFIDENTIAL_READ",ct);
            var canRestricted=await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RESTRICTED_READ",ct);
            await using var cmd=new NpgsqlCommand("""
                SELECT id,dashboard_code,dashboard_name,description,sensitivity,status,current_version,owner_user_id
                  FROM analytics_dashboards WHERE tenant_id=@t AND company_id=@c
                   AND (sensitivity IN ('PUBLIC','INTERNAL') OR (sensitivity='CONFIDENTIAL' AND @confidential)
                        OR (sensitivity='RESTRICTED' AND @restricted))
                 ORDER BY dashboard_code
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            cmd.Parameters.AddWithValue("confidential",canConfidential);cmd.Parameters.AddWithValue("restricted",canRestricted);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),description=r.GetString(3),
                    sensitivity=r.GetString(4),status=r.GetString(5),currentVersion=r.GetInt32(6),ownerUserId=r.GetGuid(7)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        group.MapPost("/",async Task<IResult>(Guid companyId,CreateAnalyticsDashboard input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var code=input.Code?.Trim().ToUpperInvariant();var name=input.Name?.Trim();var sensitivity=input.Sensitivity?.Trim().ToUpperInvariant()??"INTERNAL";
            var description=input.Description?.Trim()??"";
            if(string.IsNullOrWhiteSpace(code)||!System.Text.RegularExpressions.Regex.IsMatch(code,"^[A-Z][A-Z0-9_]{1,59}$")||
               string.IsNullOrWhiteSpace(name)||name.Length>200||description.Length>1500||!Sensitivities.Contains(sensitivity))
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"dashboard",["مشخصات داشبورد معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("INSERT INTO analytics_dashboards(id,tenant_id,company_id,dashboard_code,dashboard_name,description,sensitivity,owner_user_id,created_by) VALUES(@id,@t,@c,@code,@name,@description,@sensitivity,@actor,@actor)",c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("code",code);cmd.Parameters.AddWithValue("name",name);cmd.Parameters.AddWithValue("description",description);
                cmd.Parameters.AddWithValue("sensitivity",sensitivity);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد داشبورد تکراری است."});}
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_CREATED","ANALYTICS_DASHBOARD",id,new{code,name,sensitivity},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/dashboards/{id}",new{id,code,name,sensitivity,status="DRAFT"});
        });
        group.MapPost("/{dashboardId:guid}/versions",async Task<IResult>(Guid companyId,Guid dashboardId,CreateAnalyticsDashboardVersion input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            string? widgetError=null;
            if(input.LayoutSpec.ValueKind!=JsonValueKind.Object||input.LayoutSpec.GetRawText().Length>8000||
               input.WidgetSpec.ValueKind!=JsonValueKind.Array||input.WidgetSpec.GetArrayLength() is <1 or >24||
               !ValidateWidgets(input.WidgetSpec,out widgetError))
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"widgets",[widgetError??"ساختار چیدمان و ابزارک‌ها معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_MANAGE",ct))return Results.Forbid();
            string dashboardSensitivity;
            await using(var dash=new NpgsqlCommand("SELECT status,sensitivity FROM analytics_dashboards WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){
                dash.Parameters.AddWithValue("t",tenant);dash.Parameters.AddWithValue("c",companyId);dash.Parameters.AddWithValue("id",dashboardId);
                await using var reader=await dash.ExecuteReaderAsync(ct);
                if(!await reader.ReadAsync(ct))return Results.NotFound();
                var state=reader.GetString(0);dashboardSensitivity=reader.GetString(1);await reader.CloseAsync();
                if(state=="ARCHIVED")return Results.Conflict(new{error="داشبورد بایگانی‌شده قابل ویرایش نیست."});
                if(!await AnalyticsReportEndpoints.CanAccessSensitivity(c,tx,tenant,companyId,actor,dashboardSensitivity,ct))return Results.Forbid();
            }
            foreach(var widget in input.WidgetSpec.EnumerateArray()){
                var kind=widget.GetProperty("type").GetString();var reference=Guid.Parse(widget.GetProperty("id").GetString()!);
                var table=kind=="report"?"analytics_report_definitions":"analytics_kpi_definitions";
                await using var check=new NpgsqlCommand($"SELECT 1 FROM {table} WHERE tenant_id=@t AND company_id=@c AND id=@id AND status {(kind=="report"?"='ACTIVE'":"='ACTIVE'")}",c,tx);
                check.Parameters.AddWithValue("t",tenant);check.Parameters.AddWithValue("c",companyId);check.Parameters.AddWithValue("id",reference);
                if(await check.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"widgets",["هر ابزارک باید به گزارش یا شاخص فعال همین شرکت متصل باشد."]}});
                var accessible=kind=="report"
                    ? await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,reference,ct)
                    : await AnalyticsReportEndpoints.CanAccessKpi(c,tx,tenant,companyId,actor,reference,ct);
                if(!accessible)return Results.Forbid();
                string sourceSensitivity;
                var sourceSensitivitySql=kind=="report"
                    ? "SELECT sensitivity FROM analytics_report_definitions WHERE tenant_id=@t AND company_id=@c AND id=@id"
                    : "SELECT d.sensitivity FROM analytics_kpi_definitions k JOIN analytics_report_definitions d ON d.tenant_id=k.tenant_id AND d.company_id=k.company_id AND d.id=k.report_id WHERE k.tenant_id=@t AND k.company_id=@c AND k.id=@id";
                await using(var sourceSensitivityQuery=new NpgsqlCommand(sourceSensitivitySql,c,tx)){
                    sourceSensitivityQuery.Parameters.AddWithValue("t",tenant);sourceSensitivityQuery.Parameters.AddWithValue("c",companyId);sourceSensitivityQuery.Parameters.AddWithValue("id",reference);
                    sourceSensitivity=await sourceSensitivityQuery.ExecuteScalarAsync(ct) as string??"RESTRICTED";
                }
                if(SensitivityRank(sourceSensitivity)>SensitivityRank(dashboardSensitivity))
                    return Results.ValidationProblem(new Dictionary<string,string[]>{{"sensitivity",["سطح محرمانگی داشبورد نمی‌تواند از محرمانگی منبع ابزارک پایین‌تر باشد."]}});
            }
            int version;
            await using(var next=new NpgsqlCommand("SELECT COALESCE(max(version_number),0)+1 FROM analytics_dashboard_versions WHERE tenant_id=@t AND company_id=@c AND dashboard_id=@id",c,tx)){
                next.Parameters.AddWithValue("t",tenant);next.Parameters.AddWithValue("c",companyId);next.Parameters.AddWithValue("id",dashboardId);
                version=Convert.ToInt32(await next.ExecuteScalarAsync(ct));
            }
            var id=Guid.NewGuid();
            await using(var insert=new NpgsqlCommand("""
                INSERT INTO analytics_dashboard_versions(id,tenant_id,company_id,dashboard_id,version_number,layout_spec,widget_spec,created_by)
                VALUES(@id,@t,@c,@dashboard,@version,@layout::jsonb,@widgets::jsonb,@actor)
                """,c,tx)){
                insert.Parameters.AddWithValue("id",id);insert.Parameters.AddWithValue("t",tenant);insert.Parameters.AddWithValue("c",companyId);
                insert.Parameters.AddWithValue("dashboard",dashboardId);insert.Parameters.AddWithValue("version",version);
                insert.Parameters.AddWithValue("layout",input.LayoutSpec.GetRawText());insert.Parameters.AddWithValue("widgets",input.WidgetSpec.GetRawText());
                insert.Parameters.AddWithValue("actor",actor);await insert.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_VERSION_CREATED","ANALYTICS_DASHBOARD_VERSION",id,new{dashboardId,version},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/dashboards/{dashboardId}/versions/{id}",new{id,dashboardId,version,status="DRAFT"});
        });
        group.MapPost("/{dashboardId:guid}/versions/{versionId:guid}/publish",async Task<IResult>(Guid companyId,Guid dashboardId,Guid versionId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_MANAGE",ct))return Results.Forbid();
            await using(var dash=new NpgsqlCommand("SELECT status,sensitivity FROM analytics_dashboards WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){
                dash.Parameters.AddWithValue("t",tenant);dash.Parameters.AddWithValue("c",companyId);dash.Parameters.AddWithValue("id",dashboardId);
                await using var reader=await dash.ExecuteReaderAsync(ct);
                if(!await reader.ReadAsync(ct))return Results.NotFound();
                var state=reader.GetString(0);var sensitivity=reader.GetString(1);await reader.CloseAsync();
                if(state=="ARCHIVED")return Results.Conflict(new{error="داشبورد بایگانی‌شده قابل انتشار نیست."});
                if(!await AnalyticsReportEndpoints.CanAccessSensitivity(c,tx,tenant,companyId,actor,sensitivity,ct))return Results.Forbid();
            }
            int version;
            await using(var publish=new NpgsqlCommand("UPDATE analytics_dashboard_versions SET status='PUBLISHED',published_by=@actor,published_at=now() WHERE tenant_id=@t AND company_id=@c AND dashboard_id=@d AND id=@v AND status='DRAFT' RETURNING version_number",c,tx)){
                publish.Parameters.AddWithValue("actor",actor);publish.Parameters.AddWithValue("t",tenant);publish.Parameters.AddWithValue("c",companyId);
                publish.Parameters.AddWithValue("d",dashboardId);publish.Parameters.AddWithValue("v",versionId);
                var result=await publish.ExecuteScalarAsync(ct);if(result is null)return Results.Conflict(new{error="نسخه پیش‌نویس معتبر یافت نشد."});version=(int)result;
            }
            await using(var activate=new NpgsqlCommand("UPDATE analytics_dashboards SET status='ACTIVE',current_version=@version WHERE tenant_id=@t AND company_id=@c AND id=@d",c,tx)){
                activate.Parameters.AddWithValue("version",version);activate.Parameters.AddWithValue("t",tenant);activate.Parameters.AddWithValue("c",companyId);activate.Parameters.AddWithValue("d",dashboardId);await activate.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_PUBLISHED","ANALYTICS_DASHBOARD_VERSION",versionId,new{dashboardId,version},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{dashboardId,versionId,version,status="PUBLISHED"});
        });
        group.MapGet("/{dashboardId:guid}/current",async Task<IResult>(Guid companyId,Guid dashboardId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"ANALYTICS_DASHBOARD_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT v.id,v.version_number,v.layout_spec::text,v.widget_spec::text,d.sensitivity
                 FROM analytics_dashboards d JOIN analytics_dashboard_versions v
                  ON v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.dashboard_id=d.id
                  AND v.version_number=d.current_version AND v.status='PUBLISHED'
                 WHERE d.tenant_id=@t AND d.company_id=@c AND d.id=@id AND d.status='ACTIVE'
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",dashboardId);
            await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();
            var layout=JsonDocument.Parse(r.GetString(2)).RootElement.Clone();
            var widgets=JsonDocument.Parse(r.GetString(3)).RootElement.Clone();
            var dashboardSensitivity=r.GetString(4);
            var result=new{id=r.GetGuid(0),version=r.GetInt32(1),layout,widgets};
            await r.CloseAsync();
            if(!await AnalyticsReportEndpoints.CanAccessSensitivity(c,tx,tenant,companyId,actor,dashboardSensitivity,ct))return Results.Forbid();
            foreach(var widget in widgets.EnumerateArray()){
                var kind=widget.GetProperty("type").GetString();
                var reference=Guid.Parse(widget.GetProperty("id").GetString()!);
                var accessible=kind=="report"
                    ? await AnalyticsReportEndpoints.CanAccessReport(c,tx,tenant,companyId,actor,reference,ct)
                    : await AnalyticsReportEndpoints.CanAccessKpi(c,tx,tenant,companyId,actor,reference,ct);
                if(!accessible)return Results.Forbid();
            }
            await tx.CommitAsync(ct);return Results.Ok(result);
        });
    }
    private static int SensitivityRank(string value)=>value switch{"PUBLIC"=>0,"INTERNAL"=>1,"CONFIDENTIAL"=>2,"RESTRICTED"=>3,_=>4};

    private static bool ValidateWidgets(JsonElement widgets,out string? error){
        error=null;foreach(var widget in widgets.EnumerateArray()){
            if(widget.ValueKind!=JsonValueKind.Object||!widget.TryGetProperty("type",out var type)||type.ValueKind!=JsonValueKind.String||
               type.GetString() is not("report" or "kpi")||!widget.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.String||!Guid.TryParse(id.GetString(),out _)||
               widget.EnumerateObject().Any(p=>p.Name is not("type" or "id" or "title"))){
                error="هر ابزارک فقط باید type برابر report یا kpi و شناسه GUID داشته باشد.";return false;
            }
        }return true;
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
public sealed record CreateAnalyticsDashboard(string? Code,string? Name,string? Description,string? Sensitivity);
public sealed record CreateAnalyticsDashboardVersion(JsonElement LayoutSpec,JsonElement WidgetSpec);
