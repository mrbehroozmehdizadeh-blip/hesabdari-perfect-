using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

public static class MembershipInvitationEndpoints
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    public static void Map(WebApplication app)
    {
        var g=app.MapGroup("/api/companies/{companyId:guid}/memberships").RequireAuthorization();
        g.MapGet("/invitations",List); g.MapPost("/invitations",Create);
        g.MapPost("/invitations/{id:guid}/revoke",Revoke);
        app.MapPost("/api/membership-invitations/accept",Accept).RequireAuthorization();
    }
    private static async Task<IResult> Create(Guid companyId,CreateMembershipInvitation input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
    {
        if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
        var email=Normalize(input.Email); var role=input.RoleCode?.Trim().ToUpperInvariant();
        if(email is null||string.IsNullOrWhiteSpace(role)||role.Length>60)
            return Results.ValidationProblem(new Dictionary<string,string[]>{{"invitation",["ایمیل معتبر و نقش مجاز الزامی است."]}});
        await using var c=await ds.OpenConnectionAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await SetTenant(c,tx,tenant,ct);
        if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"MEMBERSHIPS_REQUEST",ct))return Results.Forbid();
        await using(var r=new NpgsqlCommand("SELECT is_active FROM company_roles WHERE role_code=@role",c,tx)){
            r.Parameters.AddWithValue("role",role);
            if(await r.ExecuteScalarAsync(ct) is not bool active||!active||role=="FINANCE_ADMIN")
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"roleCode",["نقش انتخاب‌شده فعال یا قابل واگذاری از مسیر دعوت نیست."]}});
        }
        await using(var expire=new NpgsqlCommand("""
            UPDATE company_invitations SET revoked_at=now()
             WHERE tenant_id=@t AND company_id=@c AND email_normalized=@e
               AND accepted_at IS NULL AND revoked_at IS NULL AND expires_at<=now()
            """,c,tx)){
            expire.Parameters.AddWithValue("t",tenant);expire.Parameters.AddWithValue("c",companyId);expire.Parameters.AddWithValue("e",email);
            await expire.ExecuteNonQueryAsync(ct);
        }
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var digest=SHA256.HashData(Encoding.ASCII.GetBytes(token)); var id=Guid.NewGuid(); var expiry=DateTimeOffset.UtcNow.Add(Lifetime);
        try{
            await using var ins=new NpgsqlCommand("""
                INSERT INTO company_invitations(id,tenant_id,company_id,email_normalized,role_code,token_hash,created_by,expires_at)
                VALUES(@id,@t,@c,@e,@r,@h,@a,@x)
                """,c,tx);
            ins.Parameters.AddWithValue("id",id);ins.Parameters.AddWithValue("t",tenant);ins.Parameters.AddWithValue("c",companyId);
            ins.Parameters.AddWithValue("e",email);ins.Parameters.AddWithValue("r",role);
            ins.Parameters.Add(new NpgsqlParameter("h",NpgsqlDbType.Bytea){Value=digest});
            ins.Parameters.AddWithValue("a",actor);ins.Parameters.AddWithValue("x",expiry);await ins.ExecuteNonQueryAsync(ct);
        }catch(PostgresException ex) when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="برای این ایمیل در این شرکت دعوت‌نامه فعال وجود دارد."});}
        await Audit(c,tx,tenant,companyId,actor,"MEMBERSHIP_INVITATION_CREATED",id,new{email,roleCode=role,expiresAt=expiry},ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/companies/{companyId}/memberships/invitations/{id}",new{id,email,roleCode=role,expiresAt=expiry,token});
    }
    private static async Task<IResult> List(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
    {
        if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
        await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
        if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"MEMBERSHIPS_READ",ct))return Results.Forbid();
        await using var cmd=new NpgsqlCommand("""
            SELECT id,email_normalized,role_code,created_by,created_at,expires_at,accepted_at,accepted_by,revoked_at
              FROM company_invitations WHERE tenant_id=@t AND company_id=@c ORDER BY created_at DESC LIMIT 500
            """,c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);var rows=new List<object>();
        await using(var rd=await cmd.ExecuteReaderAsync(ct))while(await rd.ReadAsync(ct)){
            var accepted=rd.IsDBNull(6)?(DateTimeOffset?)null:rd.GetFieldValue<DateTimeOffset>(6);
            var acceptedBy=rd.IsDBNull(7)?(Guid?)null:rd.GetGuid(7);var revoked=rd.IsDBNull(8)?(DateTimeOffset?)null:rd.GetFieldValue<DateTimeOffset>(8);
            var expiry=rd.GetFieldValue<DateTimeOffset>(5);
            rows.Add(new{id=rd.GetGuid(0),email=rd.GetString(1),roleCode=rd.GetString(2),createdBy=rd.GetGuid(3),
                createdAt=rd.GetFieldValue<DateTimeOffset>(4),expiresAt=expiry,acceptedAt=accepted,acceptedBy,revokedAt=revoked,
                status=accepted is not null?"ACCEPTED":revoked is not null?"REVOKED":expiry<=DateTimeOffset.UtcNow?"EXPIRED":"PENDING"});
        }
        await tx.CommitAsync(ct);return Results.Ok(rows);
    }
    private static async Task<IResult> Revoke(Guid companyId,Guid id,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
    {
        if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
        await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
        if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"MEMBERSHIPS_REQUEST",ct))return Results.Forbid();
        string email;string role;
        await using(var q=new NpgsqlCommand("""
            SELECT email_normalized,role_code FROM company_invitations
             WHERE tenant_id=@t AND company_id=@c AND id=@id AND created_by=@a
               AND accepted_at IS NULL AND revoked_at IS NULL AND expires_at>now() FOR UPDATE
            """,c,tx)){
            q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("a",actor);
            await using var rd=await q.ExecuteReaderAsync(ct);if(!await rd.ReadAsync(ct))return Results.NotFound();email=rd.GetString(0);role=rd.GetString(1);
        }
        await using(var u=new NpgsqlCommand("""
            UPDATE company_invitations SET revoked_at=now()
             WHERE tenant_id=@t AND company_id=@c AND id=@id AND accepted_at IS NULL AND revoked_at IS NULL
            """,c,tx)){
            u.Parameters.AddWithValue("t",tenant);u.Parameters.AddWithValue("c",companyId);u.Parameters.AddWithValue("id",id);
            if(await u.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict();
        }
        await Audit(c,tx,tenant,companyId,actor,"MEMBERSHIP_INVITATION_REVOKED",id,new{email,roleCode=role},ct);
        await tx.CommitAsync(ct);return Results.Ok(new{id,status="REVOKED"});
    }
    private static async Task<IResult> Accept(AcceptMembershipInvitation input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
    {
        if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
        var email=Normalize(user.FindFirst("email")?.Value);
        if(!string.Equals(user.FindFirst("email_verified")?.Value,"true",StringComparison.OrdinalIgnoreCase)||
           email is null||input.Token is null||input.Token.Length!=64||!input.Token.All(Uri.IsHexDigit))return Results.Unauthorized();
        var digest=SHA256.HashData(Encoding.ASCII.GetBytes(input.Token.ToUpperInvariant()));
        await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
        Guid id,company;string invitedEmail,role;
        await using(var q=new NpgsqlCommand("""
            SELECT id,company_id,email_normalized,role_code FROM company_invitations
             WHERE tenant_id=@t AND token_hash=@h AND accepted_at IS NULL AND revoked_at IS NULL AND expires_at>now() FOR UPDATE
            """,c,tx)){
            q.Parameters.AddWithValue("t",tenant);q.Parameters.Add(new NpgsqlParameter("h",NpgsqlDbType.Bytea){Value=digest});
            await using var rd=await q.ExecuteReaderAsync(ct);if(!await rd.ReadAsync(ct))return Results.Unauthorized();
            id=rd.GetGuid(0);company=rd.GetGuid(1);invitedEmail=rd.GetString(2);role=rd.GetString(3);
        }
        if(!string.Equals(email,invitedEmail,StringComparison.Ordinal))return Results.Forbid();
        await using(var r=new NpgsqlCommand("SELECT is_active FROM company_roles WHERE role_code=@r",c,tx)){
            r.Parameters.AddWithValue("r",role);
            if(await r.ExecuteScalarAsync(ct) is not bool active||!active||role=="FINANCE_ADMIN")return Results.Conflict();
        }
        await using(var ins=new NpgsqlCommand("""
            INSERT INTO company_memberships(tenant_id,company_id,user_id,role_code,is_active)
            VALUES(@t,@c,@a,@r,true) ON CONFLICT(tenant_id,company_id,user_id) DO NOTHING
            """,c,tx)){
            ins.Parameters.AddWithValue("t",tenant);ins.Parameters.AddWithValue("c",company);ins.Parameters.AddWithValue("a",actor);ins.Parameters.AddWithValue("r",role);
            if(await ins.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new{error="این هویت قبلاً در شرکت عضویت دارد؛ عضویت موجود تغییر نمی‌کند."});
        }
        await using(var u=new NpgsqlCommand("""
            UPDATE company_invitations SET accepted_at=now(),accepted_by=@a
             WHERE tenant_id=@t AND id=@id AND accepted_at IS NULL AND revoked_at IS NULL AND expires_at>now()
            """,c,tx)){
            u.Parameters.AddWithValue("a",actor);u.Parameters.AddWithValue("t",tenant);u.Parameters.AddWithValue("id",id);
            if(await u.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict();
        }
        await Audit(c,tx,tenant,company,actor,"MEMBERSHIP_INVITATION_ACCEPTED",id,new{email,roleCode=role},ct);
        await tx.CommitAsync(ct);return Results.Ok(new{companyId=company,roleCode=role,status="ACCEPTED"});
    }
    private static string? Normalize(string? value){
        var s=value?.Trim();return !string.IsNullOrWhiteSpace(s)&&s.Length<=320&&MailAddress.TryCreate(s,out var m)&&
            string.Equals(m.Address,s,StringComparison.OrdinalIgnoreCase)?s.ToLowerInvariant():null;
    }
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string ev,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("""
            INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
            VALUES(@t,@c,@a,@e,'COMPANY_INVITATION',@id,@p)
            """,c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);
        cmd.Parameters.AddWithValue("e",ev);cmd.Parameters.AddWithValue("id",id);
        cmd.Parameters.Add(new NpgsqlParameter("p",NpgsqlDbType.Jsonb){Value=JsonSerializer.Serialize(payload)});await cmd.ExecuteNonQueryAsync(ct);
    }
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){
        tenant=Guid.Empty;actor=Guid.Empty;
        return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&tenant!=Guid.Empty&&
            Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor)&&actor!=Guid.Empty;
    }
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@t,true)",c,tx);cmd.Parameters.AddWithValue("t",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record CreateMembershipInvitation(string? Email,string? RoleCode);
public sealed record AcceptMembershipInvitation(string? Token);
