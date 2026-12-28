using System.Security.Claims;
using Npgsql;

public static class DocumentCorrespondenceEndpoints
{
    public static void Map(WebApplication app)
    {
        var documents=app.MapGroup("/api/companies/{companyId:guid}/documents").RequireAuthorization();
        documents.MapGet("/",async Task<IResult>(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"DOC_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT d.id,d.document_number,d.title,d.document_type,d.confidentiality,d.status,d.partner_id,d.contract_id,d.service_case_id,
                       d.created_at,d.updated_at,v.version_number,v.original_file_name,v.mime_type,v.byte_size,v.sha256
                  FROM business_documents d LEFT JOIN LATERAL(
                    SELECT version_number,original_file_name,mime_type,byte_size,sha256 FROM business_document_versions
                     WHERE tenant_id=d.tenant_id AND company_id=d.company_id AND document_id=d.id
                     ORDER BY version_number DESC LIMIT 1
                  ) v ON true
                 WHERE d.tenant_id=@t AND d.company_id=@c ORDER BY d.updated_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),number=r.GetString(1),title=r.GetString(2),type=r.GetString(3),
                    confidentiality=r.GetString(4),status=r.GetString(5),partnerId=NullableGuid(r,6),contractId=NullableGuid(r,7),
                    serviceCaseId=NullableGuid(r,8),createdAt=r.GetFieldValue<DateTimeOffset>(9),updatedAt=r.GetFieldValue<DateTimeOffset>(10),
                    latestVersion=r.IsDBNull(11)?(int?)null:r.GetInt32(11),fileName=NullableString(r,12),mimeType=NullableString(r,13),
                    byteSize=r.IsDBNull(14)?(long?)null:r.GetInt64(14),sha256=NullableString(r,15)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        documents.MapPost("/",async Task<IResult>(Guid companyId,CreateBusinessDocument input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var number=input.DocumentNumber?.Trim();var title=input.Title?.Trim();var type=Normalize(input.Type)??"GENERAL";
            var confidentiality=Normalize(input.Confidentiality)??"INTERNAL";
            if(string.IsNullOrWhiteSpace(number)||number.Length>50||string.IsNullOrWhiteSpace(title)||title.Length>250||
               !DocumentTypes.Contains(type)||!Confidentialities.Contains(confidentiality))
                return Results.BadRequest(new{error="مشخصات سند معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"DOC_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO business_documents(id,tenant_id,company_id,document_number,title,document_type,confidentiality,partner_id,contract_id,service_case_id,created_by)
                    VALUES(@id,@t,@c,@number,@title,@type,@conf,@partner,@contract,@case,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("number",number!);cmd.Parameters.AddWithValue("title",title!);cmd.Parameters.AddWithValue("type",type);
                cmd.Parameters.AddWithValue("conf",confidentiality);Add(cmd,"partner",input.PartnerId);Add(cmd,"contract",input.ContractId);
                Add(cmd,"case",input.ServiceCaseId);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره سند تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["طرف حساب، قرارداد و درخواست خدمات باید متعلق به همین شرکت باشند."]}});}
            await Audit(c,tx,tenant,companyId,actor,"DOCUMENT_REGISTERED",id,new{number,title,type,confidentiality},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/documents/{id}",new{id,number,title,status="ACTIVE"});
        });
        documents.MapGet("/{documentId:guid}/versions",async Task<IResult>(Guid companyId,Guid documentId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"DOC_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,version_number,original_file_name,mime_type,byte_size,sha256,uploaded_by,uploaded_at
                  FROM business_document_versions WHERE tenant_id=@t AND company_id=@c AND document_id=@doc
                 ORDER BY version_number DESC
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("doc",documentId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),version=r.GetInt32(1),fileName=r.GetString(2),mimeType=r.GetString(3),
                    byteSize=r.GetInt64(4),sha256=r.GetString(5),uploadedBy=r.GetGuid(6),uploadedAt=r.GetFieldValue<DateTimeOffset>(7)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        documents.MapPost("/{documentId:guid}/versions",async Task<IResult>(Guid companyId,Guid documentId,CreateBusinessDocumentVersion input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var key=input.StorageKey?.Trim();var name=input.OriginalFileName?.Trim();var mime=input.MimeType?.Trim();
            var hash=input.Sha256?.Trim().ToLowerInvariant();
            if(string.IsNullOrWhiteSpace(key)||key.Length>500||string.IsNullOrWhiteSpace(name)||name.Length>255||
               string.IsNullOrWhiteSpace(mime)||mime.Length>120||input.ByteSize<1||input.ByteSize>1073741824||
               hash is null||hash.Length!=64||!hash.All(Uri.IsHexDigit))
                return Results.BadRequest(new{error="مشخصات نسخه سند معتبر نیست؛ کلید ذخیره‌سازی باید شناسه داخلی فضای فایل باشد."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"DOC_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            await using var cmd=new NpgsqlCommand("""
                INSERT INTO business_document_versions(id,tenant_id,company_id,document_id,version_number,storage_key,original_file_name,mime_type,byte_size,sha256,uploaded_by)
                SELECT @id,@t,@c,d.id,COALESCE(max(v.version_number),0)+1,@key,@name,@mime,@size,@hash,@actor
                  FROM business_documents d LEFT JOIN business_document_versions v
                    ON v.tenant_id=d.tenant_id AND v.company_id=d.company_id AND v.document_id=d.id
                 WHERE d.tenant_id=@t AND d.company_id=@c AND d.id=@doc AND d.status='ACTIVE'
                 GROUP BY d.id
                RETURNING version_number
                """,c,tx);
            cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            cmd.Parameters.AddWithValue("doc",documentId);cmd.Parameters.AddWithValue("key",key!);cmd.Parameters.AddWithValue("name",name!);
            cmd.Parameters.AddWithValue("mime",mime!);cmd.Parameters.AddWithValue("size",input.ByteSize);cmd.Parameters.AddWithValue("hash",hash!);
            cmd.Parameters.AddWithValue("actor",actor);
            var numberValue=await cmd.ExecuteScalarAsync(ct);if(numberValue is null)return Results.NotFound();
            await using(var touch=new NpgsqlCommand("UPDATE business_documents SET updated_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx)){
                touch.Parameters.AddWithValue("t",tenant);touch.Parameters.AddWithValue("c",companyId);touch.Parameters.AddWithValue("id",documentId);await touch.ExecuteNonQueryAsync(ct);}
            var version=Convert.ToInt32(numberValue);
            await Audit(c,tx,tenant,companyId,actor,"DOCUMENT_VERSION_REGISTERED",id,new{documentId,version,name,mime,input.ByteSize,sha256=hash},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/documents/{documentId}/versions/{id}",new{id,documentId,version,fileName=name,mimeType=mime,byteSize=input.ByteSize,sha256=hash});
        });

        var correspondence=app.MapGroup("/api/companies/{companyId:guid}/correspondence").RequireAuthorization();
        correspondence.MapGet("/",async Task<IResult>(Guid companyId,string? direction,string? status,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var dir=Normalize(direction);var state=Normalize(status);
            if((dir is not null&&!Directions.Contains(dir))||(state is not null&&!CorrespondenceStates.Contains(state)))return Results.BadRequest(new{error="فیلتر مکاتبات معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CORRESPONDENCE_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,correspondence_number,direction,subject,sender_name,recipient_name,partner_id,contract_id,service_case_id,document_id,
                       received_or_sent_at,response_due_at,responded_at,status,assigned_to,summary,created_at
                  FROM business_correspondence WHERE tenant_id=@t AND company_id=@c
                   AND (@direction IS NULL OR direction=@direction) AND (@status IS NULL OR status=@status)
                 ORDER BY CASE WHEN response_due_at IS NULL THEN 1 ELSE 0 END,response_due_at,received_or_sent_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            cmd.Parameters.AddWithValue("direction",(object?)dir??DBNull.Value);cmd.Parameters.AddWithValue("status",(object?)state??DBNull.Value);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),number=r.GetString(1),direction=r.GetString(2),subject=r.GetString(3),
                    sender=r.GetString(4),recipient=r.GetString(5),partnerId=NullableGuid(r,6),contractId=NullableGuid(r,7),
                    serviceCaseId=NullableGuid(r,8),documentId=NullableGuid(r,9),occurredAt=r.GetFieldValue<DateTimeOffset>(10),
                    responseDueAt=NullableDate(r,11),respondedAt=NullableDate(r,12),status=r.GetString(13),assignedTo=NullableGuid(r,14),
                    summary=r.GetString(15),createdAt=r.GetFieldValue<DateTimeOffset>(16)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        correspondence.MapPost("/",async Task<IResult>(Guid companyId,CreateCorrespondence input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var number=input.CorrespondenceNumber?.Trim();var direction=Normalize(input.Direction);
            var subject=input.Subject?.Trim();var sender=input.SenderName?.Trim();var recipient=input.RecipientName?.Trim();var summary=input.Summary?.Trim()??"";
            if(string.IsNullOrWhiteSpace(number)||number.Length>50||direction is null||!Directions.Contains(direction)||
               string.IsNullOrWhiteSpace(subject)||subject.Length>250||string.IsNullOrWhiteSpace(sender)||sender.Length>200||
               string.IsNullOrWhiteSpace(recipient)||recipient.Length>200||summary.Length>3000||
               (input.ResponseDueAt is not null&&input.ResponseDueAt<input.OccurredAt))
                return Results.BadRequest(new{error="اطلاعات ثبت مکاتبه معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CORRESPONDENCE_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO business_correspondence(id,tenant_id,company_id,correspondence_number,direction,subject,sender_name,recipient_name,
                      partner_id,contract_id,service_case_id,document_id,received_or_sent_at,response_due_at,assigned_to,summary,created_by)
                    VALUES(@id,@t,@c,@number,@direction,@subject,@sender,@recipient,@partner,@contract,@case,@document,@occurred,@due,@assigned,@summary,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("number",number!);cmd.Parameters.AddWithValue("direction",direction);cmd.Parameters.AddWithValue("subject",subject!);
                cmd.Parameters.AddWithValue("sender",sender!);cmd.Parameters.AddWithValue("recipient",recipient!);
                Add(cmd,"partner",input.PartnerId);Add(cmd,"contract",input.ContractId);Add(cmd,"case",input.ServiceCaseId);Add(cmd,"document",input.DocumentId);
                cmd.Parameters.AddWithValue("occurred",input.OccurredAt);Add(cmd,"due",input.ResponseDueAt);Add(cmd,"assigned",input.AssignedTo);
                cmd.Parameters.AddWithValue("summary",summary);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره ثبت مکاتبه تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["ارجاعات انتخابی باید متعلق به همین شرکت باشند."]}});}
            await History(c,tx,tenant,companyId,id,null,"REGISTERED","ثبت اولیه مکاتبه",actor,ct);
            await Audit(c,tx,tenant,companyId,actor,"CORRESPONDENCE_REGISTERED",id,new{number,direction,subject,responseDueAt=input.ResponseDueAt},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/correspondence/{id}",new{id,number,direction,subject,status="REGISTERED"});
        });
        correspondence.MapGet("/{correspondenceId:guid}/history",async Task<IResult>(Guid companyId,Guid correspondenceId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CORRESPONDENCE_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT id,from_status,to_status,note,changed_by,changed_at
                  FROM business_correspondence_history WHERE tenant_id=@t AND company_id=@c AND correspondence_id=@id
                 ORDER BY changed_at,id
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",correspondenceId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),fromStatus=NullableString(r,1),toStatus=r.GetString(2),
                    note=r.GetString(3),changedBy=r.GetGuid(4),changedAt=r.GetFieldValue<DateTimeOffset>(5)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        correspondence.MapPost("/{correspondenceId:guid}/transition",async Task<IResult>(Guid companyId,Guid correspondenceId,TransitionCorrespondence input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var next=Normalize(input.Status);var note=input.Note?.Trim()??"";
            if(next is null||!CorrespondenceStates.Contains(next)||note.Length>2000)return Results.BadRequest(new{error="وضعیت یا یادداشت معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"CORRESPONDENCE_MANAGE",ct))return Results.Forbid();
            string current;
            await using(var read=new NpgsqlCommand("SELECT status FROM business_correspondence WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){
                read.Parameters.AddWithValue("t",tenant);read.Parameters.AddWithValue("c",companyId);read.Parameters.AddWithValue("id",correspondenceId);
                var value=await read.ExecuteScalarAsync(ct);if(value is null)return Results.NotFound();current=(string)value;
            }
            var allowed=current switch{
                "REGISTERED"=>new[]{"ASSIGNED","IN_PROGRESS","CANCELLED"},
                "ASSIGNED"=>new[]{"IN_PROGRESS","CANCELLED"},
                "IN_PROGRESS"=>new[]{"RESPONDED","CANCELLED"},
                "RESPONDED"=>new[]{"CLOSED"},
                _=>Array.Empty<string>()
            };
            if(!allowed.Contains(next))return Results.Conflict(new{error="انتقال وضعیت از وضعیت فعلی مجاز نیست.",currentStatus=current});
            await using(var update=new NpgsqlCommand("""
                UPDATE business_correspondence SET status=@next,responded_at=CASE WHEN @next='RESPONDED' THEN now() ELSE responded_at END,
                       updated_at=now()
                 WHERE tenant_id=@t AND company_id=@c AND id=@id
                """,c,tx)){
                update.Parameters.AddWithValue("next",next);update.Parameters.AddWithValue("t",tenant);update.Parameters.AddWithValue("c",companyId);
                update.Parameters.AddWithValue("id",correspondenceId);await update.ExecuteNonQueryAsync(ct);
            }
            await History(c,tx,tenant,companyId,correspondenceId,current,next,note,actor,ct);
            await Audit(c,tx,tenant,companyId,actor,"CORRESPONDENCE_STATUS_CHANGED",correspondenceId,new{from=current,to=next,note},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{id=correspondenceId,previousStatus=current,status=next});
        });
    }

    private static readonly string[] DocumentTypes=["GENERAL","CONTRACT","INVOICE","CORRESPONDENCE","TECHNICAL","HR","LEGAL","FINANCIAL","PROJECT","OTHER"];
    private static readonly string[] Confidentialities=["PUBLIC","INTERNAL","CONFIDENTIAL","RESTRICTED"];
    private static readonly string[] Directions=["INBOUND","OUTBOUND"];
    private static readonly string[] CorrespondenceStates=["REGISTERED","ASSIGNED","IN_PROGRESS","RESPONDED","CLOSED","CANCELLED"];
    private static string? Normalize(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant();
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static void Add(NpgsqlCommand cmd,string name,object? value)=>cmd.Parameters.AddWithValue(name,value??DBNull.Value);
    private static Guid? NullableGuid(NpgsqlDataReader r,int i)=>r.IsDBNull(i)?(Guid?)null:r.GetGuid(i);
    private static string? NullableString(NpgsqlDataReader r,int i)=>r.IsDBNull(i)?null:r.GetString(i);
    private static DateTimeOffset? NullableDate(NpgsqlDataReader r,int i)=>r.IsDBNull(i)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(i);
    private static async Task History(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid id,string? from,string to,string note,Guid actor,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO business_correspondence_history(tenant_id,company_id,correspondence_id,from_status,to_status,note,changed_by) VALUES(@t,@c,@id,@from,@to,@note,@actor)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("id",id);Add(cmd,"from",from);
        cmd.Parameters.AddWithValue("to",to);cmd.Parameters.AddWithValue("note",note);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
    }
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,'DOCUMENT_CORRESPONDENCE',@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);
        cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateBusinessDocument(string? DocumentNumber,string? Title,string? Type,string? Confidentiality,Guid? PartnerId,Guid? ContractId,Guid? ServiceCaseId);
public sealed record CreateBusinessDocumentVersion(string? StorageKey,string? OriginalFileName,string? MimeType,long ByteSize,string? Sha256);
public sealed record CreateCorrespondence(string? CorrespondenceNumber,string? Direction,string? Subject,string? SenderName,string? RecipientName,
    Guid? PartnerId,Guid? ContractId,Guid? ServiceCaseId,Guid? DocumentId,DateTimeOffset OccurredAt,DateTimeOffset? ResponseDueAt,Guid? AssignedTo,string? Summary);
public sealed record TransitionCorrespondence(string? Status,string? Note);
