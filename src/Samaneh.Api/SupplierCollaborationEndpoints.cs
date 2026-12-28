using System.Security.Claims;
using Npgsql;

public static class SupplierCollaborationEndpoints
{
    public static void Map(WebApplication app)
    {
        var company=app.MapGroup("/api/companies/{companyId:guid}/supplier-collaboration").RequireAuthorization();
        company.MapGet("/requests",async Task<IResult>(Guid companyId,string? status,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var state=Norm(status);if(state is not null&&!States.Contains(state))return Results.BadRequest(new{error="وضعیت درخواست معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SUPPLIER_COLLAB_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT r.id,r.request_number,r.request_type,r.subject,r.description,r.status,r.supplier_partner_id,p.display_name,
                       r.due_at,r.submitted_at,r.resolved_at,r.created_at
                  FROM supplier_collaboration_requests r JOIN business_partners p
                    ON p.tenant_id=r.tenant_id AND p.company_id=r.company_id AND p.id=r.supplier_partner_id
                 WHERE r.tenant_id=@t AND r.company_id=@c AND (@s IS NULL OR r.status=@s)
                 ORDER BY r.due_at NULLS LAST,r.created_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("s",(object?)state??DBNull.Value);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))rows.Add(new{
                id=r.GetGuid(0),requestNumber=r.GetString(1),requestType=r.GetString(2),subject=r.GetString(3),description=r.GetString(4),
                status=r.GetString(5),supplierPartnerId=r.GetGuid(6),supplierName=r.GetString(7),
                dueAt=r.IsDBNull(8)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(8),
                submittedAt=r.IsDBNull(9)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(9),
                resolvedAt=r.IsDBNull(10)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(10),createdAt=r.GetFieldValue<DateTimeOffset>(11)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        company.MapPost("/requests",async Task<IResult>(Guid companyId,CreateSupplierRequest input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var number=input.RequestNumber?.Trim();var subject=input.Subject?.Trim();var desc=input.Description?.Trim()??"";var type=Norm(input.RequestType)??"GENERAL";
            if(string.IsNullOrWhiteSpace(number)||number.Length>50||string.IsNullOrWhiteSpace(subject)||subject.Length>250||desc.Length>4000||!Types.Contains(type))
                return Results.BadRequest(new{error="مشخصات درخواست تأمین‌کننده معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SUPPLIER_COLLAB_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO supplier_collaboration_requests(id,tenant_id,company_id,supplier_partner_id,request_number,request_type,subject,description,source_contract_id,source_document_id,due_at,created_by)
                    SELECT @id,@t,@c,p.id,@n,@type,@subject,@description,@contract,@document,@due,@actor
                      FROM business_partners p WHERE p.tenant_id=@t AND p.company_id=@c AND p.id=@partner
                       AND p.is_active AND p.partner_type IN('SUPPLIER','BOTH')
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("n",number);cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("subject",subject);
                cmd.Parameters.AddWithValue("description",desc);cmd.Parameters.AddWithValue("partner",input.SupplierPartnerId);
                cmd.Parameters.AddWithValue("contract",(object?)input.SourceContractId??DBNull.Value);cmd.Parameters.AddWithValue("document",(object?)input.SourceDocumentId??DBNull.Value);
                cmd.Parameters.AddWithValue("due",(object?)input.DueAt??DBNull.Value);cmd.Parameters.AddWithValue("actor",actor);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.ValidationProblem(new Dictionary<string,string[]>{{"supplierPartnerId",["تأمین‌کننده فعال همین شرکت باید انتخاب شود."]}});
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره درخواست تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["قرارداد یا سند باید متعلق به همین شرکت باشد."]}});}
            await using(var h=new NpgsqlCommand("INSERT INTO supplier_collaboration_history(tenant_id,company_id,request_id,to_status,note,changed_by) VALUES(@t,@c,@id,'OPEN','ایجاد درخواست همکاری',@a)",c,tx)){
                h.Parameters.AddWithValue("t",tenant);h.Parameters.AddWithValue("c",companyId);h.Parameters.AddWithValue("id",id);h.Parameters.AddWithValue("a",actor);await h.ExecuteNonQueryAsync(ct);}
            await Audit(c,tx,tenant,companyId,actor,"SUPPLIER_REQUEST_CREATED",id,new{number,type,input.SupplierPartnerId},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/supplier-collaboration/requests/{id}",new{id,requestNumber=number,status="OPEN"});
        });
        company.MapGet("/requests/{requestId:guid}/messages",async Task<IResult>(Guid companyId,Guid requestId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SUPPLIER_COLLAB_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT m.id,m.sender_user_id,m.sender_membership_id,m.message_body,m.document_id,m.created_at
                  FROM supplier_collaboration_messages m JOIN supplier_collaboration_requests r
                    ON r.tenant_id=m.tenant_id AND r.company_id=m.company_id AND r.id=m.request_id
                 WHERE m.tenant_id=@t AND m.company_id=@c AND m.request_id=@id ORDER BY m.created_at,m.id
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",requestId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))rows.Add(new{
                id=r.GetGuid(0),senderUserId=r.IsDBNull(1)?(Guid?)null:r.GetGuid(1),senderMembershipId=r.IsDBNull(2)?(Guid?)null:r.GetGuid(2),
                message=r.GetString(3),documentId=r.IsDBNull(4)?(Guid?)null:r.GetGuid(4),createdAt=r.GetFieldValue<DateTimeOffset>(5)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        company.MapPost("/requests/{requestId:guid}/messages",async Task<IResult>(Guid companyId,Guid requestId,SupplierMessage input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var message=input.Message?.Trim();if(string.IsNullOrWhiteSpace(message)||message.Length>5000)return Results.BadRequest(new{error="متن پیام الزامی است و حداکثر ۵۰۰۰ نویسه دارد."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SUPPLIER_COLLAB_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO supplier_collaboration_messages(id,tenant_id,company_id,request_id,sender_user_id,message_body,document_id)
                    SELECT @id,@t,@c,r.id,@actor,@message,@doc FROM supplier_collaboration_requests r
                     WHERE r.tenant_id=@t AND r.company_id=@c AND r.id=@request AND r.status IN('OPEN','SUBMITTED')
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("request",requestId);cmd.Parameters.AddWithValue("actor",actor);
                cmd.Parameters.AddWithValue("message",message);cmd.Parameters.AddWithValue("doc",(object?)input.DocumentId??DBNull.Value);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.Conflict(new{error="درخواست باز برای ارسال پیام یافت نشد."});
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.BadRequest(new{error="سند پیوست متعلق به همین شرکت نیست."});}
            await Audit(c,tx,tenant,companyId,actor,"SUPPLIER_MESSAGE_SENT",id,new{requestId},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/supplier-collaboration/messages/{id}",new{id});
        });

        company.MapPost("/memberships",async Task<IResult>(Guid companyId,InviteSupplierPortalMember input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var issuer=input.IdentityIssuer?.Trim();var subject=input.IdentitySubject?.Trim();var email=input.Email?.Trim();var name=input.DisplayName?.Trim();
            if(string.IsNullOrWhiteSpace(issuer)||issuer.Length>300||string.IsNullOrWhiteSpace(subject)||subject.Length>300||
               string.IsNullOrWhiteSpace(email)||email.Length>254||!email.Contains('@')||string.IsNullOrWhiteSpace(name)||name.Length>160)
                return Results.BadRequest(new{error="مشخصات هویت بیرونی تأمین‌کننده معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SUPPLIER_PORTAL_ADMIN",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO supplier_portal_memberships(id,tenant_id,company_id,partner_id,identity_issuer,identity_subject,email,display_name,invited_by)
                    SELECT @id,@t,@c,p.id,@issuer,@subject,@email,@name,@actor FROM business_partners p
                     WHERE p.tenant_id=@t AND p.company_id=@c AND p.id=@partner AND p.is_active AND p.partner_type IN('SUPPLIER','BOTH')
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("partner",input.SupplierPartnerId);cmd.Parameters.AddWithValue("issuer",issuer);cmd.Parameters.AddWithValue("subject",subject);
                cmd.Parameters.AddWithValue("email",email);cmd.Parameters.AddWithValue("name",name);cmd.Parameters.AddWithValue("actor",actor);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.ValidationProblem(new Dictionary<string,string[]>{{"supplierPartnerId",["تأمین‌کننده فعال همین شرکت باید انتخاب شود."]}});
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="این هویت قبلاً برای این تأمین‌کننده دعوت شده است."});}
            await Audit(c,tx,tenant,companyId,actor,"SUPPLIER_PORTAL_MEMBER_INVITED",id,new{input.SupplierPartnerId,issuer,subject},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/supplier-collaboration/memberships/{id}",new{id,status="INVITED"});
        });
        company.MapPost("/memberships/{membershipId:guid}/activate",async Task<IResult>(Guid companyId,Guid membershipId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SUPPLIER_PORTAL_ADMIN",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("UPDATE supplier_portal_memberships SET status='ACTIVE',activated_at=now(),revoked_at=NULL WHERE tenant_id=@t AND company_id=@c AND id=@id AND status='INVITED'",c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",membershipId);
            if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.Conflict(new{error="دعوت معتبر و فعال‌نشده یافت نشد."});
            await Audit(c,tx,tenant,companyId,actor,"SUPPLIER_PORTAL_MEMBER_ACTIVATED",membershipId,new{},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{id=membershipId,status="ACTIVE"});
        });
        company.MapPost("/memberships/{membershipId:guid}/revoke",async Task<IResult>(Guid companyId,Guid membershipId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SUPPLIER_PORTAL_ADMIN",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("UPDATE supplier_portal_memberships SET status='REVOKED',revoked_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id AND status<>'REVOKED'",c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",membershipId);
            if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.NotFound();
            await Audit(c,tx,tenant,companyId,actor,"SUPPLIER_PORTAL_MEMBER_REVOKED",membershipId,new{},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{id=membershipId,status="REVOKED"});
        });

        var portal=app.MapGroup("/api/supplier-portal").RequireAuthorization();
        portal.MapGet("/requests",async Task<IResult>(ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!PortalIdentity(user,out var tenant,out var issuer,out var subject)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            await using var cmd=new NpgsqlCommand("""
                SELECT r.id,r.request_number,r.request_type,r.subject,r.description,r.status,r.due_at,r.created_at
                  FROM supplier_portal_memberships m JOIN supplier_collaboration_requests r
                    ON r.tenant_id=m.tenant_id AND r.company_id=m.company_id AND r.supplier_partner_id=m.partner_id
                 WHERE m.tenant_id=@t AND m.identity_issuer=@iss AND m.identity_subject=@sub
                   AND m.status='ACTIVE' AND r.status IN('OPEN','SUBMITTED')
                 ORDER BY r.due_at NULLS LAST,r.created_at DESC LIMIT 300
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("iss",issuer);cmd.Parameters.AddWithValue("sub",subject);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))rows.Add(new{
                id=r.GetGuid(0),requestNumber=r.GetString(1),requestType=r.GetString(2),subject=r.GetString(3),description=r.GetString(4),
                status=r.GetString(5),dueAt=r.IsDBNull(6)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(6),createdAt=r.GetFieldValue<DateTimeOffset>(7)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        portal.MapPost("/requests/{requestId:guid}/messages",async Task<IResult>(Guid requestId,SupplierMessage input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!PortalIdentity(user,out var tenant,out var issuer,out var subject)||ds is null)return Results.Unauthorized();
            var message=input.Message?.Trim();if(string.IsNullOrWhiteSpace(message)||message.Length>5000)return Results.BadRequest(new{error="متن پیام معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            var id=Guid.NewGuid();
            await using var cmd=new NpgsqlCommand("""
                INSERT INTO supplier_collaboration_messages(id,tenant_id,company_id,request_id,sender_membership_id,message_body,document_id)
                SELECT @id,r.tenant_id,r.company_id,r.id,m.id,@message,@doc
                  FROM supplier_portal_memberships m JOIN supplier_collaboration_requests r
                    ON r.tenant_id=m.tenant_id AND r.company_id=m.company_id AND r.supplier_partner_id=m.partner_id
                 WHERE m.tenant_id=@t AND m.identity_issuer=@iss AND m.identity_subject=@sub AND m.status='ACTIVE'
                   AND r.id=@request AND r.status IN('OPEN','SUBMITTED')
                   AND (@doc IS NULL OR EXISTS(SELECT 1 FROM business_documents d WHERE d.tenant_id=r.tenant_id
                     AND d.company_id=r.company_id AND d.id=@doc AND d.partner_id=r.supplier_partner_id))
                """,c,tx);
            cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("iss",issuer);
            cmd.Parameters.AddWithValue("sub",subject);cmd.Parameters.AddWithValue("request",requestId);cmd.Parameters.AddWithValue("message",message);
            cmd.Parameters.AddWithValue("doc",(object?)input.DocumentId??DBNull.Value);
            if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.NotFound();
            await tx.CommitAsync(ct);return Results.Created($"/api/supplier-portal/messages/{id}",new{id});
        });
    }
    private static readonly string[] Types=["RFQ","DOCUMENT","QUALITY","DELIVERY","GENERAL"];
    private static readonly string[] States=["OPEN","SUBMITTED","ACCEPTED","DECLINED","CLOSED"];
    private static string? Norm(string? s)=>string.IsNullOrWhiteSpace(s)?null:s.Trim().ToUpperInvariant();
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static bool PortalIdentity(ClaimsPrincipal p,out Guid tenant,out string issuer,out string subject){
        tenant=Guid.Empty;issuer=p.FindFirst("iss")?.Value??"";subject=p.FindFirst("sub")?.Value??"";
        return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&issuer.Length>0&&subject.Length>0;
    }
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);
    }
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,'SUPPLIER_COLLABORATION',@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);
        cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateSupplierRequest(string? RequestNumber,string? RequestType,Guid SupplierPartnerId,string? Subject,string? Description,Guid? SourceContractId,Guid? SourceDocumentId,DateTimeOffset? DueAt);
public sealed record SupplierMessage(string? Message,Guid? DocumentId);
\npublic sealed record InviteSupplierPortalMember(Guid SupplierPartnerId,string? IdentityIssuer,string? IdentitySubject,string? Email,string? DisplayName);\n