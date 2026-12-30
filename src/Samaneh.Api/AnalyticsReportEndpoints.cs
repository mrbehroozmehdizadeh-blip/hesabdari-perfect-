using System.Security.Claims;
using System.Text;
using System.IO.Compression;
using System.Xml.Linq;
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
            var canConfidential = await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "REPORT_CONFIDENTIAL_READ", ct);
            var canRestricted = await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "REPORT_RESTRICTED_READ", ct);
            var canInventory = await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "INVENTORY_READ", ct);
            var canPayroll = await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "PAYROLL_READ", ct);
            var canInvoices = await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "INVOICES_READ", ct);
            var canTreasury = await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "TREASURY_READ", ct);
            var canBank = await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "BANK_READ", ct);
            await using var cmd = new NpgsqlCommand("""
                SELECT d.id,d.report_code,d.report_name,d.description,d.category,d.sensitivity,d.status,d.current_version,d.owner_user_id,d.created_at,d.updated_at
                  FROM analytics_report_definitions d
                 WHERE d.tenant_id=@t AND d.company_id=@c
                   AND (@category IS NULL OR d.category=@category) AND (@status IS NULL OR d.status=@status)
                   AND (d.sensitivity IN ('PUBLIC','INTERNAL') OR (d.sensitivity='CONFIDENTIAL' AND @canConfidential)
                        OR (d.sensitivity='RESTRICTED' AND @canRestricted))
                   AND (@canInventory OR NOT EXISTS(
                       SELECT 1 FROM analytics_report_versions v
                        WHERE v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.report_id=d.id
                          AND v.status='PUBLISHED' AND v.query_spec->>'source'='inventory_movements'))
                   AND (@canPayroll OR NOT EXISTS(
                       SELECT 1 FROM analytics_report_versions v
                        WHERE v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.report_id=d.id
                          AND v.status='PUBLISHED' AND v.query_spec->>'source'='payroll_summary'))
                   AND (@canInvoices OR NOT EXISTS(
                       SELECT 1 FROM analytics_report_versions v
                        WHERE v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.report_id=d.id
                          AND v.status='PUBLISHED' AND v.query_spec->>'source'='invoice_aging'))
                   AND (@canTreasury OR NOT EXISTS(
                       SELECT 1 FROM analytics_report_versions v
                        WHERE v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.report_id=d.id
                          AND v.status='PUBLISHED' AND v.query_spec->>'source'='treasury_instruments'))
                   AND (@canBank OR NOT EXISTS(
                       SELECT 1 FROM analytics_report_versions v
                        WHERE v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.report_id=d.id
                          AND v.status='PUBLISHED' AND v.query_spec->>'source'='bank_statement_positions'))
                 ORDER BY d.category,d.report_code LIMIT 500
                """, c, tx);
            cmd.Parameters.AddWithValue("t", tenant); cmd.Parameters.AddWithValue("c", companyId);
            cmd.Parameters.AddWithValue("category", (object?)cat ?? DBNull.Value);
            cmd.Parameters.AddWithValue("status", (object?)state ?? DBNull.Value);
            cmd.Parameters.AddWithValue("canConfidential", canConfidential);
            cmd.Parameters.AddWithValue("canRestricted", canRestricted);
            cmd.Parameters.AddWithValue("canInventory", canInventory);
            cmd.Parameters.AddWithValue("canPayroll", canPayroll);
            cmd.Parameters.AddWithValue("canInvoices", canInvoices);
            cmd.Parameters.AddWithValue("canTreasury", canTreasury);
            cmd.Parameters.AddWithValue("canBank", canBank);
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
            if(!await CanAccessReport(c,tx,tenant,companyId,actor,reportId,ct))return Results.Forbid();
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
            if(!ValidateSchemas(input.ParameterSchema,input.OutputSchema,input.QuerySpec.GetProperty("source").GetString()!,out var schemaError))
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"schema",[schemaError!]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CATALOG_MANAGE",ct))return Results.Forbid();
            if(!await CanAccessReport(c,tx,tenant,companyId,actor,reportId,ct))return Results.Forbid();
            var requestedSource=input.QuerySpec.GetProperty("source").GetString();
            if(requestedSource=="inventory_movements" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
            if(requestedSource=="payroll_summary"){
                if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PAYROLL_READ",ct))return Results.Forbid();
                await using var sensitivityCheck=new NpgsqlCommand("SELECT sensitivity FROM analytics_report_definitions WHERE tenant_id=@t AND company_id=@c AND id=@r",c,tx);
                sensitivityCheck.Parameters.AddWithValue("t",tenant);sensitivityCheck.Parameters.AddWithValue("c",companyId);sensitivityCheck.Parameters.AddWithValue("r",reportId);
                var sensitivity=await sensitivityCheck.ExecuteScalarAsync(ct) as string;
                if(sensitivity is not ("CONFIDENTIAL" or "RESTRICTED"))
                    return Results.ValidationProblem(new Dictionary<string,string[]>{{"sensitivity",["گزارش تجمیعی حقوق و دستمزد باید حداقل سطح محرمانه داشته باشد."]}});
            }
            if(requestedSource=="invoice_aging" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct))return Results.Forbid();
            if(requestedSource=="treasury_instruments" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_READ",ct))return Results.Forbid();
            if(requestedSource=="bank_statement_positions" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_READ",ct))return Results.Forbid();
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
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_REPORT_VERSION_CREATED","ANALYTICS_REPORT_VERSION",id,new{reportId,version,source=input.QuerySpec.GetProperty("source").GetString()},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/analytics/reports/{reportId}/versions/{id}",new{id,reportId,version,status="DRAFT"});
        });

        group.MapPost("/{reportId:guid}/versions/{versionId:guid}/publish", async Task<IResult> (Guid companyId, Guid reportId, Guid versionId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_CATALOG_MANAGE",ct))return Results.Forbid();
            if(!await CanAccessReport(c,tx,tenant,companyId,actor,reportId,ct))return Results.Forbid();
            await using(var source=new NpgsqlCommand("""
                SELECT query_spec->>'source' FROM analytics_report_versions
                 WHERE tenant_id=@t AND company_id=@c AND report_id=@r AND id=@v AND status='DRAFT'
                """,c,tx)){
                source.Parameters.AddWithValue("t",tenant);source.Parameters.AddWithValue("c",companyId);
                source.Parameters.AddWithValue("r",reportId);source.Parameters.AddWithValue("v",versionId);
                var sourceCode=await source.ExecuteScalarAsync(ct) as string;
                if(sourceCode=="inventory_movements" &&
                   !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
                if(sourceCode=="payroll_summary"){
                    if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PAYROLL_READ",ct))return Results.Forbid();
                    await using var sensitivityCheck=new NpgsqlCommand("SELECT sensitivity FROM analytics_report_definitions WHERE tenant_id=@t AND company_id=@c AND id=@r",c,tx);
                    sensitivityCheck.Parameters.AddWithValue("t",tenant);sensitivityCheck.Parameters.AddWithValue("c",companyId);sensitivityCheck.Parameters.AddWithValue("r",reportId);
                    var sensitivity=await sensitivityCheck.ExecuteScalarAsync(ct) as string;
                    if(sensitivity is not ("CONFIDENTIAL" or "RESTRICTED"))
                        return Results.ValidationProblem(new Dictionary<string,string[]>{{"sensitivity",["گزارش تجمیعی حقوق و دستمزد باید حداقل سطح محرمانه داشته باشد."]}});
                }
                if(sourceCode=="invoice_aging" &&
                   !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct))return Results.Forbid();
                if(sourceCode=="treasury_instruments" &&
                   !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_READ",ct))return Results.Forbid();
                if(sourceCode=="bank_statement_positions" &&
                   !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_READ",ct))return Results.Forbid();
            }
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
            Guid versionId; string parameterSchemaJson; string querySpecJson;
            await using(var report=new NpgsqlCommand("""
                SELECT v.id,v.parameter_schema::text,v.query_spec::text,d.sensitivity FROM analytics_report_definitions d
                JOIN analytics_report_versions v ON v.tenant_id=d.tenant_id AND v.company_id=d.company_id
                  AND v.report_id=d.id AND v.version_number=d.current_version AND v.status='PUBLISHED'
                 WHERE d.tenant_id=@t AND d.company_id=@c AND d.id=@r AND d.status='ACTIVE'
                """,c,tx)){
                report.Parameters.AddWithValue("t",tenant);report.Parameters.AddWithValue("c",companyId);report.Parameters.AddWithValue("r",reportId);
                await using var rr=await report.ExecuteReaderAsync(ct);
                if(!await rr.ReadAsync(ct))return Results.Conflict(new{error="گزارش نسخه منتشرشده و فعال ندارد."});
                versionId=rr.GetGuid(0);parameterSchemaJson=rr.GetString(1);querySpecJson=rr.GetString(2);
                var sensitivity=rr.GetString(3);
                await rr.CloseAsync();
                if(!await CanAccessSensitivity(c,tx,tenant,companyId,actor,sensitivity,ct))return Results.Forbid();
            }
            using var querySpec=JsonDocument.Parse(querySpecJson);
            var sourceCode=querySpec.RootElement.GetProperty("source").GetString()!;
            using(var schema=JsonDocument.Parse(parameterSchemaJson)){
                if(!ValidateRunParameters(schema.RootElement,input.Parameters,sourceCode,out var parameterError))
                    return Results.ValidationProblem(new Dictionary<string,string[]>{{"parameters",[parameterError!]}});
            }
            var dimensions=querySpec.RootElement.GetProperty("dimensions");
            var measures=querySpec.RootElement.GetProperty("measures");
            var includeAccount=dimensions.EnumerateArray().Any(x=>x.GetString()=="account");
            var includeItem=dimensions.EnumerateArray().Any(x=>x.GetString()=="item");
            var includeWarehouse=dimensions.EnumerateArray().Any(x=>x.GetString()=="warehouse");
            var includePeriod=dimensions.EnumerateArray().Any(x=>x.GetString()=="period");
            var includeCurrency=dimensions.EnumerateArray().Any(x=>x.GetString()=="currency");
            var requestedMeasures=measures.EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal);
            var asOfDate=DateOnly.ParseExact(input.Parameters.GetProperty("asOfDate").GetString()!,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            if(sourceCode=="inventory_movements" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
            if(sourceCode=="payroll_summary" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PAYROLL_READ",ct))return Results.Forbid();
            if(sourceCode=="invoice_aging" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct))return Results.Forbid();
            if(sourceCode=="treasury_instruments" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_READ",ct))return Results.Forbid();
            if(sourceCode=="bank_statement_positions" &&
               !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"BANK_READ",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            await using(var cmd=new NpgsqlCommand("""
                INSERT INTO analytics_report_runs(id,tenant_id,company_id,report_id,report_version_id,requested_by,parameters)
                VALUES(@id,@t,@c,@r,@version,@actor,@parameters::jsonb)
                """,c,tx)){
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("r",reportId);cmd.Parameters.AddWithValue("version",versionId);cmd.Parameters.AddWithValue("actor",actor);
                cmd.Parameters.AddWithValue("parameters",input.Parameters.GetRawText());await cmd.ExecuteNonQueryAsync(ct);
            }
            await using(var start=new NpgsqlCommand("UPDATE analytics_report_runs SET status='RUNNING',started_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx)){
                start.Parameters.AddWithValue("t",tenant);start.Parameters.AddWithValue("c",companyId);start.Parameters.AddWithValue("id",id);await start.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_REPORT_RUN_STARTED","ANALYTICS_REPORT_RUN",id,new{reportId,versionId},ct);
            await using(var timeout=new NpgsqlCommand("SET LOCAL statement_timeout='15000'",c,tx))await timeout.ExecuteNonQueryAsync(ct);
            await using(var savepoint=new NpgsqlCommand("SAVEPOINT analytics_report_execution",c,tx))await savepoint.ExecuteNonQueryAsync(ct);
            var rows=new List<Dictionary<string,object?>>();
            var succeeded=false;
            try{
                string sql;
                if(sourceCode=="general_ledger"){
                    sql=includeAccount?"""
                        SELECT a.account_code,a.account_name,COALESCE(sum(gl.debit_amount),0),COALESCE(sum(gl.credit_amount),0),
                               COALESCE(sum(gl.debit_amount-gl.credit_amount),0)
                          FROM general_ledger_lines gl
                          JOIN accounts a ON a.tenant_id=gl.tenant_id AND a.company_id=gl.company_id AND a.id=gl.account_id
                         WHERE gl.tenant_id=@t AND gl.company_id=@c AND gl.entry_date<=@asOfDate
                         GROUP BY a.account_code,a.account_name ORDER BY a.account_code LIMIT 1001
                        """:"""
                        SELECT COALESCE(sum(gl.debit_amount),0),COALESCE(sum(gl.credit_amount),0),
                               COALESCE(sum(gl.debit_amount-gl.credit_amount),0)
                          FROM general_ledger_lines gl
                         WHERE gl.tenant_id=@t AND gl.company_id=@c AND gl.entry_date<=@asOfDate LIMIT 1001
                        """;
                }else if(sourceCode=="inventory_movements"){
                    var itemColumns=includeItem?"i.item_code,i.item_name,":"";
                    var warehouseColumns=includeWarehouse?"w.warehouse_code,w.warehouse_name,":"";
                    var groupColumns=string.Join(",",new[]{includeItem?"i.item_code":null,includeItem?"i.item_name":null,
                        includeWarehouse?"w.warehouse_code":null,includeWarehouse?"w.warehouse_name":null}.Where(x=>x is not null));
                    var projection=itemColumns+warehouseColumns;
                    sql=$"""
                        SELECT {projection}COALESCE(sum(m.quantity_delta),0),COALESCE(sum(CASE WHEN m.quantity_delta>0 THEN m.extended_cost ELSE -m.extended_cost END),0)
                          FROM inventory_stock_movements m
                          JOIN inventory_documents d ON d.tenant_id=m.tenant_id AND d.company_id=m.company_id AND d.id=m.document_id
                          JOIN inventory_items i ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.item_id
                          JOIN inventory_warehouses w ON w.tenant_id=m.tenant_id AND w.company_id=m.company_id AND w.id=m.warehouse_id
                         WHERE m.tenant_id=@t AND m.company_id=@c AND d.document_status='POSTED' AND d.document_date<=@asOfDate
                         {(groupColumns.Length>0?$"GROUP BY {groupColumns} ORDER BY {groupColumns}":"")} LIMIT 1001
                        """;
                }else if(sourceCode=="payroll_summary"){
                    var periodColumns=includePeriod?"p.period_code,p.period_start,p.period_end,":"";
                    var currencyColumns=includeCurrency?"pr.currency_code,":"";
                    var groupColumns=string.Join(",",new[]{includePeriod?"p.period_code":null,includePeriod?"p.period_start":null,
                        includePeriod?"p.period_end":null,includeCurrency?"pr.currency_code":null}.Where(x=>x is not null));
                    sql=$"""
                        SELECT {periodColumns}{currencyColumns}
                               COALESCE(sum(pr.gross_earnings),0),COALESCE(sum(pr.employee_deductions),0),
                               COALESCE(sum(pr.income_tax),0),COALESCE(sum(pr.employer_contributions),0),
                               COALESCE(sum(pr.net_pay),0),COALESCE(sum(pr.employee_count),0)
                          FROM payroll_runs pr
                          JOIN payroll_periods p ON p.tenant_id=pr.tenant_id AND p.company_id=pr.company_id AND p.id=pr.payroll_period_id
                         WHERE pr.tenant_id=@t AND pr.company_id=@c AND pr.run_status IN ('APPROVED','POSTED')
                           AND p.period_end<=@asOfDate
                         {(groupColumns.Length>0?$"GROUP BY {groupColumns} ORDER BY {groupColumns}":"")} LIMIT 1001
                        """;
                }else if(sourceCode=="invoice_aging"){
                    var groupColumns="d.invoice_type,d.currency_code,CASE WHEN d.due_date>=@asOfDate THEN 'NOT_DUE' WHEN @asOfDate-d.due_date<=30 THEN 'DUE_1_30' WHEN @asOfDate-d.due_date<=60 THEN 'DUE_31_60' WHEN @asOfDate-d.due_date<=90 THEN 'DUE_61_90' ELSE 'DUE_OVER_90' END";
                    sql=$"""
                        WITH invoice_balances AS (
                            SELECT d.id,d.invoice_type,d.currency_code,d.due_date,d.grand_total,
                                   COALESCE(sum(s.amount) FILTER(WHERE s.settlement_date<=@asOfDate),0) AS settled_amount
                              FROM invoice_documents d
                              LEFT JOIN invoice_settlements s ON s.tenant_id=d.tenant_id AND s.company_id=d.company_id
                               AND s.invoice_id=d.id AND s.settlement_date<=@asOfDate
                             WHERE d.tenant_id=@t AND d.company_id=@c AND d.invoice_date<=@asOfDate
                           AND d.currency_code=@currencyCode
                             GROUP BY d.id
                        )
                        SELECT invoice_type,currency_code,
                               CASE WHEN due_date>=@asOfDate THEN 'NOT_DUE' WHEN @asOfDate-due_date<=30 THEN 'DUE_1_30'
                                    WHEN @asOfDate-due_date<=60 THEN 'DUE_31_60' WHEN @asOfDate-due_date<=90 THEN 'DUE_61_90' ELSE 'DUE_OVER_90' END,
                               COALESCE(count(*),0),COALESCE(sum(grand_total),0),COALESCE(sum(settled_amount),0),
                               COALESCE(sum(grand_total-settled_amount),0),
                               COALESCE(sum(CASE WHEN due_date<@asOfDate THEN grand_total-settled_amount ELSE 0 END),0)
                          FROM invoice_balances
                         GROUP BY invoice_type,currency_code,3 ORDER BY invoice_type,currency_code,3 LIMIT 1001
                        """;
                }else if(sourceCode=="treasury_instruments"){
                    sql=$"""
                        WITH active_allocations AS (
                            SELECT a.tenant_id,a.company_id,a.instrument_id,
                                   COALESCE(sum(a.amount) FILTER(WHERE r.id IS NULL),0) AS allocated_amount
                              FROM treasury_instrument_invoice_allocations a
                              LEFT JOIN treasury_instrument_invoice_allocation_reversals r
                                ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
                             WHERE a.tenant_id=@t AND a.company_id=@c
                             GROUP BY a.tenant_id,a.company_id,a.instrument_id
                        )
                        SELECT i.instrument_type,i.currency_code,
                               CASE WHEN i.due_date<@asOfDate THEN 'OVERDUE'
                                    WHEN i.due_date=@asOfDate THEN 'DUE_TODAY'
                                    WHEN i.due_date<=@asOfDate+30 THEN 'DUE_1_30'
                                    WHEN i.due_date<=@asOfDate+60 THEN 'DUE_31_60'
                                    WHEN i.due_date<=@asOfDate+90 THEN 'DUE_61_90'
                                    ELSE 'DUE_OVER_90' END,
                               i.instrument_status,count(*)::bigint,COALESCE(sum(i.amount),0),
                               COALESCE(sum(COALESCE(a.allocated_amount,0)),0),
                               COALESCE(sum(i.amount-COALESCE(a.allocated_amount,0)),0)
                          FROM treasury_instruments i
                          LEFT JOIN active_allocations a
                            ON a.tenant_id=i.tenant_id AND a.company_id=i.company_id AND a.instrument_id=i.id
                         WHERE i.tenant_id=@t AND i.company_id=@c AND i.issue_date<=@asOfDate
                           AND i.instrument_status IN ('RECEIVED','DEPOSITED','ISSUED')
                         GROUP BY i.instrument_type,i.currency_code,3,i.instrument_status
                         ORDER BY i.currency_code,i.instrument_type,3,i.instrument_status LIMIT 1001
                        """;
                }else{
                    sql=$"""
                        WITH latest_statement AS (
                            SELECT DISTINCT ON (s.tenant_id,s.company_id,s.bank_account_id)
                                   s.tenant_id,s.company_id,s.bank_account_id,s.statement_date,
                                   s.opening_balance,s.closing_balance
                              FROM bank_statements s
                             WHERE s.tenant_id=@t AND s.company_id=@c AND s.statement_date<=@asOfDate
                             ORDER BY s.tenant_id,s.company_id,s.bank_account_id,
                                      s.statement_date DESC,s.imported_at DESC,s.id DESC
                        )
                        SELECT b.bank_name,b.account_title,b.currency_code,s.statement_date,
                               count(*)::bigint,COALESCE(sum(s.opening_balance),0),COALESCE(sum(s.closing_balance),0)
                          FROM latest_statement s
                          JOIN bank_accounts b ON b.tenant_id=s.tenant_id AND b.company_id=s.company_id AND b.id=s.bank_account_id
                         WHERE b.tenant_id=@t AND b.company_id=@c AND b.is_active
                         GROUP BY b.bank_name,b.account_title,b.currency_code,s.statement_date
                         ORDER BY b.currency_code,b.bank_name,b.account_title,s.statement_date DESC LIMIT 1001
                        """;
                }
                await using var query=new NpgsqlCommand(sql,c,tx){CommandTimeout=20};
                query.Parameters.AddWithValue("t",tenant);query.Parameters.AddWithValue("c",companyId);query.Parameters.AddWithValue("asOfDate",asOfDate);
                if(sourceCode=="invoice_aging")query.Parameters.AddWithValue("currencyCode",input.Parameters.GetProperty("currencyCode").GetString()!);
                await using var reader=await query.ExecuteReaderAsync(ct);
                while(await reader.ReadAsync(ct)){
                    if(rows.Count>=1000)throw new InvalidOperationException("REPORT_ROW_LIMIT");
                    var row=new Dictionary<string,object?>();
                    if(sourceCode=="general_ledger"){
                        var offset=includeAccount?2:0;
                        if(includeAccount){row["accountCode"]=reader.GetString(0);row["accountName"]=reader.GetString(1);}
                        var debit=reader.GetDecimal(offset);var credit=reader.GetDecimal(offset+1);var net=reader.GetDecimal(offset+2);
                        if(requestedMeasures.Contains("debit"))row["debit"]=debit;
                        if(requestedMeasures.Contains("credit"))row["credit"]=credit;
                        if(requestedMeasures.Contains("net"))row["net"]=net;
                    }else if(sourceCode=="inventory_movements"){
                        var offset=0;
                        if(includeItem){row["itemCode"]=reader.GetString(offset++);row["itemName"]=reader.GetString(offset++);}
                        if(includeWarehouse){row["warehouseCode"]=reader.GetString(offset++);row["warehouseName"]=reader.GetString(offset++);}
                        var quantity=reader.GetDecimal(offset);var value=reader.GetDecimal(offset+1);
                        if(requestedMeasures.Contains("quantity"))row["quantity"]=quantity;
                        if(requestedMeasures.Contains("inventory_value"))row["inventory_value"]=value;
                    }else if(sourceCode=="payroll_summary"){
                        var offset=0;
                        if(includePeriod){row["periodCode"]=reader.GetString(offset++);row["periodStart"]=reader.GetFieldValue<DateOnly>(offset++);row["periodEnd"]=reader.GetFieldValue<DateOnly>(offset++);}
                        if(includeCurrency)row["currencyCode"]=reader.GetString(offset++);
                        var gross=reader.GetDecimal(offset++);var deductions=reader.GetDecimal(offset++);
                        var tax=reader.GetDecimal(offset++);var employer=reader.GetDecimal(offset++);
                        var net=reader.GetDecimal(offset++);var employees=reader.GetInt64(offset);
                        if(requestedMeasures.Contains("gross_earnings"))row["gross_earnings"]=gross;
                        if(requestedMeasures.Contains("employee_deductions"))row["employee_deductions"]=deductions;
                        if(requestedMeasures.Contains("income_tax"))row["income_tax"]=tax;
                        if(requestedMeasures.Contains("employer_contributions"))row["employer_contributions"]=employer;
                        if(requestedMeasures.Contains("net_pay"))row["net_pay"]=net;
                        if(requestedMeasures.Contains("employee_count"))row["employee_count"]=employees;
                    }else if(sourceCode=="invoice_aging"){
                        var count=reader.GetInt64(3);var invoiced=reader.GetDecimal(4);var settled=reader.GetDecimal(5);
                        var outstanding=reader.GetDecimal(6);var overdue=reader.GetDecimal(7);
                        row["invoiceType"]=reader.GetString(0);row["currencyCode"]=reader.GetString(1);row["agingBucket"]=reader.GetString(2);
                        if(requestedMeasures.Contains("invoice_count"))row["invoice_count"]=count;
                        if(requestedMeasures.Contains("invoiced_amount"))row["invoiced_amount"]=invoiced;
                        if(requestedMeasures.Contains("settled_amount"))row["settled_amount"]=settled;
                        if(requestedMeasures.Contains("outstanding_amount"))row["outstanding_amount"]=outstanding;
                        if(requestedMeasures.Contains("overdue_amount"))row["overdue_amount"]=overdue;
                    }else if(sourceCode=="treasury_instruments"){
                        var count=reader.GetInt64(4);var face=reader.GetDecimal(5);var allocated=reader.GetDecimal(6);var unallocated=reader.GetDecimal(7);
                        row["instrumentType"]=reader.GetString(0);row["currencyCode"]=reader.GetString(1);
                        row["maturityBucket"]=reader.GetString(2);row["instrumentStatus"]=reader.GetString(3);
                        if(requestedMeasures.Contains("instrument_count"))row["instrument_count"]=count;
                        if(requestedMeasures.Contains("face_amount"))row["face_amount"]=face;
                        if(requestedMeasures.Contains("allocated_amount"))row["allocated_amount"]=allocated;
                        if(requestedMeasures.Contains("unallocated_amount"))row["unallocated_amount"]=unallocated;
                    }else{
                        row["bankName"]=reader.GetString(0);row["accountTitle"]=reader.GetString(1);
                        row["currencyCode"]=reader.GetString(2);row["statementDate"]=reader.GetFieldValue<DateOnly>(3);
                        var count=reader.GetInt64(4);var opening=reader.GetDecimal(5);var closing=reader.GetDecimal(6);
                        if(requestedMeasures.Contains("account_count"))row["account_count"]=count;
                        if(requestedMeasures.Contains("opening_balance"))row["opening_balance"]=opening;
                        if(requestedMeasures.Contains("closing_balance"))row["closing_balance"]=closing;
                    }
                    rows.Add(row);
                }
                await reader.CloseAsync();
                await using var store=new NpgsqlCommand("""
                    INSERT INTO analytics_report_run_results(tenant_id,company_id,run_id,result_json)
                    VALUES(@t,@c,@id,@result::jsonb)
                    """,c,tx);
                store.Parameters.AddWithValue("t",tenant);store.Parameters.AddWithValue("c",companyId);store.Parameters.AddWithValue("id",id);
                store.Parameters.AddWithValue("result",JsonSerializer.Serialize(rows));await store.ExecuteNonQueryAsync(ct);
                await using var complete=new NpgsqlCommand("""
                    UPDATE analytics_report_runs SET status='SUCCEEDED',finished_at=now(),
                      result_storage_key=@key,result_row_count=@count
                     WHERE tenant_id=@t AND company_id=@c AND id=@id
                    """,c,tx);
                complete.Parameters.AddWithValue("key","db://analytics_report_run_results/"+id);complete.Parameters.AddWithValue("count",rows.Count);
                complete.Parameters.AddWithValue("t",tenant);complete.Parameters.AddWithValue("c",companyId);complete.Parameters.AddWithValue("id",id);
                await complete.ExecuteNonQueryAsync(ct);
                succeeded=true;
            }catch(Exception ex) when(ex is NpgsqlException || ex is InvalidOperationException){
                await using(var rollback=new NpgsqlCommand("ROLLBACK TO SAVEPOINT analytics_report_execution",c,tx))await rollback.ExecuteNonQueryAsync(ct);
                var error=ex is InvalidOperationException&&ex.Message=="REPORT_ROW_LIMIT"?"REPORT_ROW_LIMIT":"REPORT_QUERY_FAILED";
                await using var fail=new NpgsqlCommand("""
                    UPDATE analytics_report_runs SET status='FAILED',finished_at=now(),error_code=@error
                     WHERE tenant_id=@t AND company_id=@c AND id=@id
                    """,c,tx);
                fail.Parameters.AddWithValue("error",error);fail.Parameters.AddWithValue("t",tenant);fail.Parameters.AddWithValue("c",companyId);fail.Parameters.AddWithValue("id",id);
                await fail.ExecuteNonQueryAsync(ct);
            }
            await Audit(c,tx,tenant,companyId,actor,"ANALYTICS_REPORT_RUN_FINISHED","ANALYTICS_REPORT_RUN",id,new{reportId,versionId,rowCount=rows.Count},ct);
            await tx.CommitAsync(ct);
            var status=succeeded?"SUCCEEDED":"FAILED";
            return Results.Ok(new{id,reportId,versionId,status,rowCount=status=="SUCCEEDED"?rows.Count:(int?)null,
                resultUrl=status=="SUCCEEDED"?$"/api/companies/{companyId}/analytics/reports/runs/{id}/result":null});
        });

        group.MapGet("/runs/{runId:guid}/result", async Task<IResult> (Guid companyId, Guid runId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RUN",ct))return Results.Forbid();
            if(!await CanAccessRun(c,tx,tenant,companyId,actor,runId,ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT r.result_json::text FROM analytics_report_run_results r
                JOIN analytics_report_runs x ON x.tenant_id=r.tenant_id AND x.company_id=r.company_id AND x.id=r.run_id
                 WHERE r.tenant_id=@t AND r.company_id=@c AND r.run_id=@id AND x.status='SUCCEEDED'
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",runId);
            var result=await cmd.ExecuteScalarAsync(ct) as string;
            await tx.CommitAsync(ct);
            return result is null?Results.NotFound():Results.Content(result,"application/json");
        });

        group.MapGet("/runs/{runId:guid}", async Task<IResult> (Guid companyId, Guid runId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RUN",ct))return Results.Forbid();
            if(!await CanAccessRun(c,tx,tenant,companyId,actor,runId,ct))return Results.Forbid();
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
        group.MapGet("/runs/{runId:guid}/export.xlsx", async Task<IResult> (Guid companyId, Guid runId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RUN",ct))return Results.Forbid();
            if(!await CanAccessRun(c,tx,tenant,companyId,actor,runId,ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("SELECT result_json::text FROM analytics_report_run_results WHERE tenant_id=@t AND company_id=@c AND run_id=@id",c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",runId);
            var json=await cmd.ExecuteScalarAsync(ct) as string;await tx.CommitAsync(ct);if(json is null)return Results.NotFound();
            return Results.File(BuildXlsx(json),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",$"report-{runId}.xlsx");
        });

        group.MapGet("/runs/{runId:guid}/export.csv", async Task<IResult> (Guid companyId, Guid runId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RUN",ct))return Results.Forbid();
            if(!await CanAccessRun(c,tx,tenant,companyId,actor,runId,ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("SELECT result_json::text FROM analytics_report_run_results WHERE tenant_id=@t AND company_id=@c AND run_id=@id",c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",runId);
            var json=await cmd.ExecuteScalarAsync(ct) as string;await tx.CommitAsync(ct);if(json is null)return Results.NotFound();
            using var doc=JsonDocument.Parse(json);var output=new StringBuilder();
            var columns=doc.RootElement.GetArrayLength()>0?doc.RootElement[0].EnumerateObject().Select(p=>p.Name).ToArray():Array.Empty<string>();
            output.AppendLine(string.Join(",",columns.Select(CsvEscape)));
            foreach(var row in doc.RootElement.EnumerateArray())
                output.AppendLine(string.Join(",",columns.Select(key=>row.TryGetProperty(key,out var v)?CsvEscape(v.ToString()):"")));
            return Results.File(new UTF8Encoding(true).GetBytes(output.ToString()),"text/csv; charset=utf-8",$"report-{runId}.csv");
        });

        group.MapPost("/runs/{runId:guid}/cancel", async Task<IResult> (Guid companyId, Guid runId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct) =>
        {
            if (!Identity(user, out var tenant, out var actor) || ds is null) return Results.Unauthorized();
            await using var c = await ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await SetTenant(c, tx, tenant, ct);
            if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "REPORT_RUN", ct)) return Results.Forbid();
            if (!await CanAccessRun(c, tx, tenant, companyId, actor, runId, ct)) return Results.Forbid();

            Guid reportId;
            await using (var cancel = new NpgsqlCommand("""
                UPDATE analytics_report_runs
                   SET status='CANCELLED',
                       started_at=COALESCE(started_at,requested_at),
                       finished_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND id=@id
                   AND requested_by=@actor AND status='QUEUED'
                RETURNING report_id
                """, c, tx))
            {
                cancel.Parameters.AddWithValue("t", tenant);
                cancel.Parameters.AddWithValue("c", companyId);
                cancel.Parameters.AddWithValue("id", runId);
                cancel.Parameters.AddWithValue("actor", actor);
                var value = await cancel.ExecuteScalarAsync(ct);
                if (value is not Guid id)
                {
                    await using var state = new NpgsqlCommand("""
                        SELECT status,requested_by FROM analytics_report_runs
                         WHERE tenant_id=@t AND company_id=@c AND id=@id
                        """, c, tx);
                    state.Parameters.AddWithValue("t", tenant);
                    state.Parameters.AddWithValue("c", companyId);
                    state.Parameters.AddWithValue("id", runId);
                    await using var reader = await state.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct) || reader.GetGuid(1) != actor) return Results.NotFound();
                    return Results.Conflict(new { error = "فقط اجرای در صف و متعلق به درخواست‌کننده قابل لغو است.", status = reader.GetString(0) });
                }
                reportId = id;
            }

            await Audit(c, tx, tenant, companyId, actor, "ANALYTICS_REPORT_RUN_CANCELLED",
                "ANALYTICS_REPORT_RUN", runId, new { reportId }, ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { runId, reportId, status = "CANCELLED" });
        });
    }


    private static async Task<bool> CanAccessRun(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,Guid runId,CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand("SELECT report_id FROM analytics_report_runs WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("id",runId);
        var value=await cmd.ExecuteScalarAsync(ct);
        return value is Guid reportId && await CanAccessReport(c,tx,tenant,company,actor,reportId,ct);
    }
    public static async Task<bool> CanAccessReport(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,Guid reportId,CancellationToken ct)
    {
        string? sensitivity;bool hasInventorySource;bool hasPayrollSource;bool hasInvoiceSource;bool hasTreasurySource;bool hasBankSource;
        await using(var cmd=new NpgsqlCommand("""
            SELECT d.sensitivity,
                   COALESCE(bool_or(v.query_spec->>'source'='inventory_movements'),false),
                   COALESCE(bool_or(v.query_spec->>'source'='payroll_summary'),false),
                   COALESCE(bool_or(v.query_spec->>'source'='invoice_aging'),false),
                   COALESCE(bool_or(v.query_spec->>'source'='treasury_instruments'),false),
                   COALESCE(bool_or(v.query_spec->>'source'='bank_statement_positions'),false)
              FROM analytics_report_definitions d
              LEFT JOIN analytics_report_versions v
                ON v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.report_id=d.id AND v.status='PUBLISHED'
             WHERE d.tenant_id=@t AND d.company_id=@c AND d.id=@id
             GROUP BY d.sensitivity
            """,c,tx)){
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("id",reportId);
            await using var reader=await cmd.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))return false;
            sensitivity=reader.GetString(0);hasInventorySource=reader.GetBoolean(1);hasPayrollSource=reader.GetBoolean(2);
            hasInvoiceSource=reader.GetBoolean(3);hasTreasurySource=reader.GetBoolean(4);hasBankSource=reader.GetBoolean(5);
        }
        if(!await CanAccessSensitivity(c,tx,tenant,company,actor,sensitivity!,ct))return false;
        if(hasInventorySource &&
           !await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,"INVENTORY_READ",ct))return false;
        if(hasPayrollSource && (sensitivity is not ("CONFIDENTIAL" or "RESTRICTED") ||
           !await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,"PAYROLL_READ",ct)))return false;
        if(hasInvoiceSource &&
           !await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,"INVOICES_READ",ct))return false;
        if(hasTreasurySource &&
           !await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,"TREASURY_READ",ct))return false;
        if(hasBankSource &&
           !await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,"BANK_READ",ct))return false;
        return true;
    }
    public static async Task<bool> CanAccessKpi(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,Guid kpiId,CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand("SELECT report_id FROM analytics_kpi_definitions WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("id",kpiId);
        var value=await cmd.ExecuteScalarAsync(ct);
        return value is Guid reportId && await CanAccessReport(c,tx,tenant,company,actor,reportId,ct);
    }
    public static async Task<bool> CanAccessSensitivity(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string sensitivity,CancellationToken ct)
    {
        if(sensitivity is "PUBLIC" or "INTERNAL")return true;
        if(sensitivity=="CONFIDENTIAL")
            return await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,"REPORT_CONFIDENTIAL_READ",ct);
        if(sensitivity=="RESTRICTED")
            return await AuthorizationQueries.HasPermission(c,tx,tenant,company,actor,"REPORT_RESTRICTED_READ",ct);
        return false;
    }
    private static bool ValidateAllowlistedSpec(JsonElement spec,out string? error)
    {
        error=null;
        if(spec.ValueKind!=JsonValueKind.Object||!spec.TryGetProperty("source",out var source)||source.ValueKind!=JsonValueKind.String||
           !spec.TryGetProperty("dimensions",out var dimensions)||dimensions.ValueKind!=JsonValueKind.Array||
           !spec.TryGetProperty("measures",out var measures)||measures.ValueKind!=JsonValueKind.Array)
        {error="منبع، ابعاد و سنجه‌های گزارش باید به‌صورت ساختاریافته تعیین شوند.";return false;}
        var sourceCode=source.GetString();
        HashSet<string> allowedDimensions;
        HashSet<string> allowedMeasures;
        int maxDimensions;
        if(sourceCode=="general_ledger"){
            allowedDimensions=new HashSet<string>{"account"};allowedMeasures=new HashSet<string>{"debit","credit","net"};maxDimensions=1;
        }else if(sourceCode=="inventory_movements"){
            allowedDimensions=new HashSet<string>{"item","warehouse"};allowedMeasures=new HashSet<string>{"quantity","inventory_value"};maxDimensions=2;
        }else if(sourceCode=="payroll_summary"){
            allowedDimensions=new HashSet<string>{"period","currency"};
            allowedMeasures=new HashSet<string>{"gross_earnings","employee_deductions","income_tax","employer_contributions","net_pay","employee_count"};
            maxDimensions=2;
        }else if(sourceCode=="invoice_aging"){
            allowedDimensions=new HashSet<string>{"invoice_type","currency","aging_bucket"};
            allowedMeasures=new HashSet<string>{"invoice_count","invoiced_amount","settled_amount","outstanding_amount","overdue_amount"};
            maxDimensions=3;
        }else if(sourceCode=="treasury_instruments"){
            allowedDimensions=new HashSet<string>{"instrument_type","currency","maturity_bucket","instrument_status"};
            allowedMeasures=new HashSet<string>{"instrument_count","face_amount","allocated_amount","unallocated_amount"};
            maxDimensions=4;
        }else if(sourceCode=="bank_statement_positions"){
            allowedDimensions=new HashSet<string>{"bank_account","currency","statement_date"};
            allowedMeasures=new HashSet<string>{"account_count","opening_balance","closing_balance"};
            maxDimensions=3;
        }else{
            error="منبع گزارش در فهرست مجاز نیست.";return false;
        }
        var dimensionValues=dimensions.EnumerateArray().ToArray();
        var measureValues=measures.EnumerateArray().ToArray();
        if(dimensionValues.Length>maxDimensions||measureValues.Length is <1 || measureValues.Length>allowedMeasures.Count||
           dimensionValues.Any(x=>x.ValueKind!=JsonValueKind.String||!allowedDimensions.Contains(x.GetString()!))||
           measureValues.Any(x=>x.ValueKind!=JsonValueKind.String||!allowedMeasures.Contains(x.GetString()!))||
           dimensionValues.Select(x=>x.GetString()).Distinct(StringComparer.Ordinal).Count()!=dimensionValues.Length||
           measureValues.Select(x=>x.GetString()).Distinct(StringComparer.Ordinal).Count()!=measureValues.Length||
           (sourceCode=="payroll_summary" && (dimensionValues.Length!=2 ||
             !dimensionValues.Any(x=>x.GetString()=="period") || !dimensionValues.Any(x=>x.GetString()=="currency")))||
           (sourceCode=="invoice_aging" && (dimensionValues.Length!=3 ||
             !dimensionValues.Any(x=>x.GetString()=="invoice_type") || !dimensionValues.Any(x=>x.GetString()=="currency") ||
             !dimensionValues.Any(x=>x.GetString()=="aging_bucket"))) ||
           (sourceCode=="treasury_instruments" && (dimensionValues.Length!=4 ||
             !dimensionValues.Any(x=>x.GetString()=="instrument_type") || !dimensionValues.Any(x=>x.GetString()=="currency") ||
             !dimensionValues.Any(x=>x.GetString()=="maturity_bucket") || !dimensionValues.Any(x=>x.GetString()=="instrument_status"))) ||
           (sourceCode=="bank_statement_positions" && (dimensionValues.Length!=3 ||
             !dimensionValues.Any(x=>x.GetString()=="bank_account") || !dimensionValues.Any(x=>x.GetString()=="currency") ||
             !dimensionValues.Any(x=>x.GetString()=="statement_date"))))
        {error="ابعاد یا سنجه انتخابی در فهرست مجاز نیست، تکراری است یا ابعاد اجباری منبع رعایت نشده است.";return false;}
        if(spec.EnumerateObject().Any(p=>p.Name is not ("source" or "dimensions" or "measures")))
        {error="ویژگی ناشناخته در مشخصات گزارش مجاز نیست.";return false;}
        return true;
    }

    private static byte[] BuildXlsx(string json)
    {
        XNamespace main="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace packageRel="http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace content="http://schemas.openxmlformats.org/package/2006/content-types";
        using var document=JsonDocument.Parse(json);
        var columns=document.RootElement.GetArrayLength()>0?document.RootElement[0].EnumerateObject().Select(p=>p.Name).ToArray():Array.Empty<string>();
        var sheetData=new XElement(main+"sheetData");
        var header=new XElement(main+"row",new XAttribute("r",1));
        for(var i=0;i<columns.Length;i++)header.Add(new XElement(main+"c",new XAttribute("r",ExcelCell(i+1,1)),new XAttribute("t","inlineStr"),
            new XElement(main+"is",new XElement(main+"t",new XAttribute(XNamespace.Xml+"space","preserve"),columns[i]))));
        sheetData.Add(header);
        var rowNumber=2;
        foreach(var row in document.RootElement.EnumerateArray()){
            var xmlRow=new XElement(main+"row",new XAttribute("r",rowNumber));
            for(var i=0;i<columns.Length;i++){
                if(!row.TryGetProperty(columns[i],out var value))continue;
                var cellRef=ExcelCell(i+1,rowNumber);
                if(value.ValueKind==JsonValueKind.Number&&value.TryGetDecimal(out var number))
                    xmlRow.Add(new XElement(main+"c",new XAttribute("r",cellRef),new XElement(main+"v",number.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                else if(value.ValueKind==JsonValueKind.True||value.ValueKind==JsonValueKind.False)
                    xmlRow.Add(new XElement(main+"c",new XAttribute("r",cellRef),new XAttribute("t","b"),new XElement(main+"v",value.ValueKind==JsonValueKind.True?"1":"0")));
                else
                    xmlRow.Add(new XElement(main+"c",new XAttribute("r",cellRef),new XAttribute("t","inlineStr"),
                        new XElement(main+"is",new XElement(main+"t",new XAttribute(XNamespace.Xml+"space","preserve"),value.ToString()))));
            }
            sheetData.Add(xmlRow);rowNumber++;
        }
        var worksheet=new XDocument(new XElement(main+"worksheet",sheetData));
        var workbook=new XDocument(new XElement(main+"workbook",new XAttribute(XNamespace.Xmlns+"r",rel),
            new XElement(main+"sheets",new XElement(main+"sheet",new XAttribute("name","Report"),new XAttribute("sheetId",1),new XAttribute(rel+"id","rId1")))));
        var workbookRels=new XDocument(new XElement(packageRel+"Relationships",
            new XElement(packageRel+"Relationship",new XAttribute("Id","rId1"),new XAttribute("Type","http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),new XAttribute("Target","worksheets/sheet1.xml"))));
        var rootRels=new XDocument(new XElement(packageRel+"Relationships",
            new XElement(packageRel+"Relationship",new XAttribute("Id","rId1"),new XAttribute("Type","http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),new XAttribute("Target","xl/workbook.xml"))));
        var types=new XDocument(new XElement(content+"Types",
            new XElement(content+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(content+"Default",new XAttribute("Extension","xml"),new XAttribute("ContentType","application/xml")),
            new XElement(content+"Override",new XAttribute("PartName","/xl/workbook.xml"),new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(content+"Override",new XAttribute("PartName","/xl/worksheets/sheet1.xml"),new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));
        using var memory=new MemoryStream();
        using(var archive=new ZipArchive(memory,ZipArchiveMode.Create,true)){
            WriteXlsxPart(archive,"[Content_Types].xml",types);
            WriteXlsxPart(archive,"_rels/.rels",rootRels);
            WriteXlsxPart(archive,"xl/workbook.xml",workbook);
            WriteXlsxPart(archive,"xl/_rels/workbook.xml.rels",workbookRels);
            WriteXlsxPart(archive,"xl/worksheets/sheet1.xml",worksheet);
        }
        return memory.ToArray();
    }
    private static string ExcelCell(int column,int row)
    {
        var name="";
        while(column>0){var remainder=(column-1)%26;name=(char)('A'+remainder)+name;column=(column-1)/26;}
        return name+row.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    private static void WriteXlsxPart(ZipArchive archive,string path,XDocument document)
    {
        var entry=archive.CreateEntry(path,CompressionLevel.Optimal);
        using var stream=entry.Open();document.Save(stream);
    }
    private static string CsvEscape(string value)
    {
        var numericNegative=value.StartsWith("-",StringComparison.Ordinal)&&decimal.TryParse(value,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out _);
        var safe=value.Length>0&&"=+@".Contains(value[0])||(value.StartsWith("-",StringComparison.Ordinal)&&!numericNegative)?"'"+value:value;
        return "\""+safe.Replace("\"","\"\"")+"\"";
    }
    private static bool ValidateSchemas(JsonElement parameters,JsonElement output,string sourceCode,out string? error)
    {
        error=null;
        var allowedColumns=sourceCode switch{
            "general_ledger"=>new[]{"accountCode","accountName","debit","credit","net"},
            "inventory_movements"=>new[]{"itemCode","itemName","warehouseCode","warehouseName","quantity","inventory_value"},
            "payroll_summary"=>new[]{"periodCode","periodStart","periodEnd","currencyCode","gross_earnings","employee_deductions","income_tax","employer_contributions","net_pay","employee_count"},
            "invoice_aging"=>new[]{"invoiceType","currencyCode","agingBucket","invoice_count","invoiced_amount","settled_amount","outstanding_amount","overdue_amount"},
            "treasury_instruments"=>new[]{"instrumentType","currencyCode","maturityBucket","instrumentStatus","instrument_count","face_amount","allocated_amount","unallocated_amount"},
            "bank_statement_positions"=>new[]{"bankName","accountTitle","currencyCode","statementDate","account_count","opening_balance","closing_balance"},
            _=>Array.Empty<string>()
        };
        var invoiceSource=sourceCode=="invoice_aging";
        if(parameters.ValueKind!=JsonValueKind.Object||parameters.EnumerateObject().Count()!=(invoiceSource?2:1)||
           !parameters.TryGetProperty("asOfDate",out var date)||date.ValueKind!=JsonValueKind.Object||
           !date.TryGetProperty("type",out var type)||type.ValueKind!=JsonValueKind.String||type.GetString()!="date"||
           !date.TryGetProperty("required",out var required)||required.ValueKind!=JsonValueKind.True||
           (invoiceSource&&(!parameters.TryGetProperty("currencyCode",out var currency)||currency.ValueKind!=JsonValueKind.Object||
             !currency.TryGetProperty("type",out var currencyType)||currencyType.ValueKind!=JsonValueKind.String||currencyType.GetString()!="string"||
             !currency.TryGetProperty("required",out var currencyRequired)||currencyRequired.ValueKind!=JsonValueKind.True))||
           output.ValueKind!=JsonValueKind.Object||!output.TryGetProperty("columns",out var columns)||columns.ValueKind!=JsonValueKind.Array||
           columns.GetArrayLength()==0||columns.GetArrayLength()>allowedColumns.Length||
           columns.EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String||!allowedColumns.Contains(x.GetString()))||
           columns.EnumerateArray().Select(x=>x.GetString()).Distinct(StringComparer.Ordinal).Count()!=columns.GetArrayLength())
        {error="پارامترها و ستون‌های خروجی باید با منبع گزارش و فهرست مجاز همان منبع سازگار باشند.";return false;}
        return true;
    }
    private static bool ValidateRunParameters(JsonElement schema,JsonElement values,string sourceCode,out string? error)
    {
        error=null;
        if(schema.ValueKind!=JsonValueKind.Object||values.ValueKind!=JsonValueKind.Object||
           !schema.TryGetProperty("asOfDate",out var dateField)||dateField.ValueKind!=JsonValueKind.Object||
           !dateField.TryGetProperty("type",out var dateType)||dateType.ValueKind!=JsonValueKind.String||dateType.GetString()!="date"||
           !dateField.TryGetProperty("required",out var dateRequired)||dateRequired.ValueKind!=JsonValueKind.True||
           !values.TryGetProperty("asOfDate",out var date)||date.ValueKind!=JsonValueKind.String||
           !DateOnly.TryParseExact(date.GetString(),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))
        {error="پارامتر asOfDate با قالب YYYY-MM-DD الزامی است.";return false;}
        if(sourceCode=="invoice_aging"){
            if(!schema.TryGetProperty("currencyCode",out var currencyField)||currencyField.ValueKind!=JsonValueKind.Object||
               !currencyField.TryGetProperty("type",out var currencyType)||currencyType.ValueKind!=JsonValueKind.String||currencyType.GetString()!="string"||
               !currencyField.TryGetProperty("required",out var currencyRequired)||currencyRequired.ValueKind!=JsonValueKind.True||
               !values.TryGetProperty("currencyCode",out var currency)||currency.ValueKind!=JsonValueKind.String||
               !System.Text.RegularExpressions.Regex.IsMatch(currency.GetString()??"","^[A-Z]{3}$")||
               values.EnumerateObject().Count()!=2)
            {error="برای گزارش سنی فاکتورها، currencyCode سه‌حرفی و asOfDate الزامی است تا ارزها با هم جمع نشوند.";return false;}
        }else if(values.EnumerateObject().Count()!=1){
            error="برای این منبع فقط پارامتر asOfDate مجاز است.";return false;
        }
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
