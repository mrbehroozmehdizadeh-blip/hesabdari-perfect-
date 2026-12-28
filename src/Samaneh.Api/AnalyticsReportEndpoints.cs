using System.Security.Claims;
using System.Text.Json;
using Npgsql;

public static class AnalyticsReportEndpoints
{
    private static readonly HashSet<string> Categories = new(StringComparer.Ordinal)
    { "FINANCE","ACCOUNTING","TREASURY","SALES","PURCHASE","INVENTORY","PRODUCTION","HR","EXECUTIVE","OTHER" };
    private static readonly HashSet<string> Sensitivities = new(StringComparer.Ordinal)
    { "PUBLIC","INTERNAL","CONFIDENTIAL","RESTRICTED" };

    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/analytics/reports").RequireAuthorization();

        group.MapGet("/", async Task<IResult> (Guid companyId, string? category, string? status, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var cat = Normalize(category); var state = Normalize(status);
            if ((cat is not null && !Categories.Contains(cat)) || (state is not null && !new[] { "DRAFT","ACTIVE","ARCHIVED" }.Contains(state)))
                return Results.BadRequest(new { error = "فیلتر گزارش معتبر نیست." });
            await using var c = await ds.OpenConnectionAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "REPORT_CATALOG_READ", ct)) return Results.Forbid();
            await using var cmd = new NpgsqlCommand("""
                SELECT id,report_code,report_name,description,category,sensitivity,status,current_version,owner_user_id,created_at,updated_at
                  FROM analytics_report_definitions
                 WHERE tenant_id=@t AND company_id=@c
                   AND (@category IS NULL OR category=@category) AND (@status IS NULL OR status=@status)
                 ORDER BY category,report_code LIMIT 500
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            cmd.Parameters.AddWithValue("category", (object?)cat ?? DBNull.Value);
            cmd.Parameters.AddWithValue("status", (object?)state ?? DBNull.Value);
            var rows = new List<object>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) rows.Add(new { id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),description=r.GetString(3),
                    category=r.GetString(4),sensitivity=r.GetString(5),status=r.GetString(6),currentVersion=r.GetInt32(7),
                    ownerUserId=r.GetGuid(8),createdAt=r.GetFieldValue<DateTimeOffset>(9),updatedAt=r.GetFieldValue<DateTimeOffset>(10) });
            await tx.CommitAsync(ct); return Results.Ok(rows);
        });

        group.MapPost("/", async Task<IResult> (Guid companyId, CreateAnalyticsReport input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            var code=input.Code?.Trim().ToUpperInvariant(); var name=input.Name?.Trim(); var description=input.Description?.Trim()??"";
            var category=Normalize(input.Category)??"FINANCE"; var sensitivity=Normalize(input.Sensitivity)??"INTERNAL";
            if (string.IsNullOrWhiteSpace(code)||code.Length>60||!System.Text.RegularExpressions.Regex.IsMatch(code,"^[A-Z][A-Z0-9_]{1,59}$")||
                string.IsNullOrWhiteSpace(name)||name.Length>200||description.Length>1500||!Categories.Contains(category)||!Sensitivities.Contains(sensitivity))
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"report",["کد، عنوان، طبقه‌بندی یا سطح محرمانگی گزارش معتبر نیست."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CATALOG_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO analytics_report_definitions(id,tenant_id,company_id,report_code,report_name,description,category,sensitivity,owner_user_id,created_by)
                    VALUES(@id,@t,@c,@code,@name,@description,@category,@sensitivity,@actor,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("code",code);cmd.Parameters.AddWithValue("name",name);cmd.Parameters.AddWithValue("description",description);
                cmd.Parameters.AddWithValue("category",category);cmd.Parameters.AddWithValue("sensitivity",sensitivity);cmd.Parameters.AddWithValue("actor",actor);
                await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد گزارش در این شرکت قبلاً ثبت شده است."});}
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_REPORT_CREATED","ANALYTICS_REPORT",id,new{code,name,category,sensitivity},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/reports/{id}",new{id,code,name,category,sensitivity,status="DRAFT",currentVersion=0});
        });

        group.MapGet("/{reportId:guid}/versions", async Task<IResult> (Guid companyId, Guid reportId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CATALOG_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,version_number,status,query_spec,parameter_schema,output_schema,created_by,created_at,published_by,published_at
                  FROM analytics_report_versions WHERE tenant_id=@t AND company_id=@c AND report_id=@r
                 ORDER BY version_number DESC
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("r",reportId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),version=r.GetInt32(1),status=r.GetString(2),
                    querySpec=r.GetString(3),parameterSchema=r.GetString(4),outputSchema=r.GetString(5),createdBy=r.GetGuid(6),
                    createdAt=r.GetFieldValue<DateTimeOffset>(7),publishedBy=r.IsDBNull(8)?(Guid?)null:r.GetGuid(8),
                    publishedAt=r.IsDBNull(9)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(9)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });

        group.MapPost("/{reportId:guid}/versions", async Task<IResult> (Guid companyId, Guid reportId, CreateAnalyticsReportVersion input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            if(!ValidateAllowlistedSpec(input.QuerySpec,out var validationError))return Results.ValidationProblem(new Dictionary<string,string[]>{{"querySpec",[validationError!]}});
            if(input.ParameterSchema.ValueKind!=JsonValueKind.Object||input.OutputSchema.ValueKind!=JsonValueKind.Object||
               JsonSerializer.Serialize(input.ParameterSchema).Length>8000||JsonSerializer.Serialize(input.OutputSchema).Length>8000)
                return Results.BadRequest(new{error="ساختار پارامتر و خروجی باید شیء JSON معتبر و محدود باشد."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CATALOG_MANAGE",ct))return Results.Forbid();
            int version;
            await using(var report=new NpgsqlCommand("SELECT status,current_version FROM analytics_report_definitions WHERE tenant_id=@t AND company_id=@c AND id=@r FOR UPDATE",c,tx)){
                report.Parameters.AddWithValue("t",tenant);report.Parameters.AddWithValue("c",companyId);report.Parameters.AddWithValue("r",reportId);
                var state=await report.ExecuteScalarAsync(ct) as string;if(state is null)return Results.NotFound();
                if(state=="ARCHIVED")return Results.Conflict(new{error="برای گزارش بایگانی‌شده نسخه جدید ساخته نمی‌شود."});
            }
            await using(var nextVersion=new NpgsqlCommand("SELECT COALESCE(max(version_number),0)+1 FROM analytics_report_versions WHERE tenant_id=@t AND company_id=@c AND report_id=@r",c,tx)){
                nextVersion.Parameters.AddWithValue("t",tenant);nextVersion.Parameters.AddWithValue("c",companyId);nextVersion.Parameters.AddWithValue("r",reportId);
                version=Convert.ToInt32(await nextVersion.ExecuteScalarAsync(ct));
            }
            var id=Guid.NewGuid();
            await using(var cmd=new NpgsqlCommand("""
                INSERT INTO analytics_report_versions(id,tenant_id,company_id,report_id,version_number,query_spec,parameter_schema,output_schema,created_by)
                VALUES(@id,@t,@c,@r,@v,@query::jsonb,@parameters::jsonb,@output::jsonb,@actor)
                """,c,tx)){
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("r",reportId);
                cmd.Parameters.AddWithValue("v",version);cmd.Parameters.AddWithValue("query",input.QuerySpec.GetRawText());
                cmd.Parameters.AddWithValue("parameters",input.ParameterSchema.GetRawText());cmd.Parameters.AddWithValue("output",input.OutputSchema.GetRawText());
                cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_REPORT_VERSION_CREATED","ANALYTICS_REPORT_VERSION",id,new{reportId,version,source="general_ledger"},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/reports/{reportId}/versions/{id}",new{id,reportId,version,status="DRAFT"});
        });

        group.MapPost("/{reportId:guid}/versions/{versionId:guid}/publish", async Task<IResult> (Guid companyId, Guid reportId, Guid versionId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CATALOG_MANAGE",ct))return Results.Forbid();
            await using(var report=new NpgsqlCommand("SELECT status FROM analytics_report_definitions WHERE tenant_id=@t AND company_id=@c AND id=@r FOR UPDATE",c,tx)){
                report.Parameters.AddWithValue("t",tenant);report.Parameters.AddWithValue("c",companyId);report.Parameters.AddWithValue("r",reportId);
                var state=await report.ExecuteScalarAsync(ct) as string;if(state is null)return Results.NotFound();
                if(state=="ARCHIVED")return Results.Conflict(new{error="گزارش بایگانی‌شده قابل انتشار نیست."});
            }
            int version;
            await using(var publish=new NpgsqlCommand("""
                UPDATE analytics_report_versions SET status='PUBLISHED',published_by=@actor,published_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND report_id=@r AND id=@v AND status='DRAFT'
                RETURNING version_number
                """,c,tx)){
                publish.Parameters.AddWithValue("actor",actor);publish.Parameters.AddWithValue("t",tenant);publish.Parameters.AddWithValue("c",companyId);
                publish.Parameters.AddWithValue("r",reportId);publish.Parameters.AddWithValue("v",versionId);
                var value=await publish.ExecuteScalarAsync(ct);if(value is null)return Results.Conflict(new{error="نسخه پیش‌نویس معتبر برای انتشار یافت نشد."});version=(int)value;
            }
            await using(var activate=new NpgsqlCommand("""
                UPDATE analytics_report_definitions SET status='ACTIVE',current_version=@version,updated_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND id=@r
                """,c,tx)){
                activate.Parameters.AddWithValue("version",version);activate.Parameters.AddWithValue("t",tenant);activate.Parameters.AddWithValue("c",companyId);activate.Parameters.AddWithValue("r",reportId);
                await activate.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_REPORT_VERSION_PUBLISHED","ANALYTICS_REPORT_VERSION",versionId,new{reportId,version},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{reportId,versionId,version,status="PUBLISHED"});
        });

        group.MapPost("/{reportId:guid}/runs", async Task<IResult> (Guid companyId, Guid reportId, RequestAnalyticsReportRun input, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            if(input.Parameters.ValueKind!=JsonValueKind.Object||JsonSerializer.Serialize(input.Parameters).Length>16000)
                return Results.BadRequest(new{error="پارامترهای اجرا باید یک شیء JSON معتبر با اندازه محدود باشند."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RUN",ct))return Results.Forbid();
            Guid versionId; string parameterSchemaJson;
            await using(var report=new NpgsqlCommand("""
                SELECT v.id,v.parameter_schema::text FROM analytics_report_definitions d
                JOIN analytics_report_versions v ON v.tenant_id=d.tenant_id AND v.company_id=d.company_id
                  AND v.report_id=d.id AND v.version_number=d.current_version AND v.status='PUBLISHED'
                 WHERE d.tenant_id=@t AND d.company_id=@c AND d.id=@r AND d.status='ACTIVE'
                """,c,tx)){
                report.Parameters.AddWithValue("t",tenant);report.Parameters.AddWithValue("c",companyId);report.Parameters.AddWithValue("r",reportId);
                await using var rr=await report.ExecuteReaderAsync(ct);
                if(!await rr.ReadAsync(ct))return Results.Conflict(new{error="گزارش نسخه منتشرشده و فعال ندارد."});
                versionId=rr.GetGuid(0);parameterSchemaJson=rr.GetString(1);
            }
            using(var schema=JsonDocument.Parse(parameterSchemaJson)){
                if(!ValidateRunParameters(schema.RootElement,input.Parameters,out var parameterError))
                    return Results.ValidationProblem(new Dictionary<string,string[]>{{"parameters",[parameterError!]}});
            }
            var id=Guid.NewGuid();
            await using(var cmd=new NpgsqlCommand("""
                INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
                VALUES(@id,@t,@c,@r,@version,@actor,@parameters::jsonb)
                """,c,tx)){
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("r",reportId);cmd.Parameters.AddWithValue("version",versionId);cmd.Parameters.AddWithValue("actor",actor);
                cmd.Parameters.AddWithValue("parameters",input.Parameters.GetRawText());await cmd.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_REPORT_RUN_REQUESTED","ANALYTICS_REPORT_RUN",id,new{reportId,versionId},ct);
            await tx.CommitAsync(ct);return Results.Accepted($"/api/companies/{companyId}/analytics/reports/runs/{id}",new{id,reportId,versionId,status="QUEUED"});
        });

        group.MapGet("/runs/{runId:guid}", async Task<IResult> (Guid companyId, Guid runId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RUN",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,report_id,report_version_id,requested_by,status,parameters,requested_at,started_at,finished_at,result_storage_key,result_row_count,error_code
                 FROM analytics_report_runs WHERE tenant_id=@t AND company_id=@c AND id=@id
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",runId);
            await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();
            var row=new{id=r.GetGuid(0),reportId=r.GetGuid(1),reportVersionId=r.GetGuid(2),requestedBy=r.GetGuid(3),status=r.GetString(4),
                parameters=r.GetString(5),requestedAt=r.GetFieldValue<DateTimeOffset>(6),startedAt=r.IsDBNull(7)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(7),
                finishedAt=r.IsDBNull(8)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(8),resultStorageKey=r.IsDBNull(9)?null:r.GetString(9),
                resultRowCount=r.IsDBNull(10)?(long?)null:r.GetInt64(10),errorCode=r.IsDBNull(11)?null:r.GetString(11)};
            await r.CloseAsync();await tx.CommitAsync(ct);return Results.Ok(row);
        });
    }

    private static bool ValidateAllowlistedSpec(JsonElement spec,out string? error)
    {
        error=null;
        if(spec.ValueKind!=JsonValueKind.Object||!spec.TryGetProperty("source",out var source)||source.ValueKind!=JsonValueKind.String||source.GetString()!="general_ledger"||
           !spec.TryGetProperty("dimensions",out var dimensions)||dimensions.ValueKind!=JsonValueKind.Array||
           !spec.TryGetProperty("measures",out var measures)||measures.ValueKind!=JsonValueKind.Array)
        {error="در این نسخه فقط منبع general_ledger با ابعاد و سنجه‌های مجاز پشتیبانی می‌شود.";return false;}
        var allowedDimensions=new HashSet<string>{"account"};
        var allowedMeasures=new HashSet<string>{"debit","credit","net"};
        if(dimensions.GetArrayLength()>1||measures.GetArrayLength() is <1 or >3||
           dimensions.EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String||!allowedDimensions.Contains(x.GetString()!))||
           measures.EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String||!allowedMeasures.Contains(x.GetString()!)))
        {error="ابعاد یا سنجه انتخابی در فهرست مجاز نیست.";return false;}
        if(spec.EnumerateObject().Any(p=>p.Name is not ("source" or "dimensions" or "measures")))
        {error="ویژگی ناشناخته در مشخصات گزارش مجاز نیست.";return false;}
        return true;
    }
    private static bool ValidateRunParameters(JsonElement schema,JsonElement values,out string? error)
    {
        error=null;
        if(schema.ValueKind!=JsonValueKind.Object||values.ValueKind!=JsonValueKind.Object||
           !schema.TryGetProperty("asOfDate",out var field)||field.ValueKind!=JsonValueKind.Object||
           !field.TryGetProperty("type",out var type)||type.ValueKind!=JsonValueKind.String||type.GetString()!="date"||
           !field.TryGetProperty("required",out var required)||required.ValueKind!=JsonValueKind.True||
           values.EnumerateObject().Count()!=1||!values.TryGetProperty("asOfDate",out var date)||date.ValueKind!=JsonValueKind.String||
           !DateOnly.TryParseExact(date.GetString(),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))
        {error="برای گزارش دفتر کل فقط پارامتر الزامی asOfDate با قالب YYYY-MM-DD مجاز است.";return false;}
        return true;
    }
    private static string? Normalize(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant();
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
            VALUES(@t,@c,@actor,@type,@entity,@id,@payload::jsonb)
            """,c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("actor",actor);
        cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);
        cmd.Parameters.AddWithValue("payload",JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateAnalyticsReport(string? Code,string? Name,string? Description,string? Category,string? Sensitivity);
public sealed record CreateAnalyticsReportVersion(JsonElement QuerySpec,JsonElement ParameterSchema,JsonElement OutputSchema);
public sealed record RequestAnalyticsReportRun(JsonElement Parameters);
