using System.Security.Claims;
using Npgsql;

public static class MembershipDirectoryEndpoints
{
    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/companies/{companyId:guid}/memberships")
            .RequireAuthorization();
        group.MapGet("/", ListMemberships);
        group.MapGet("/roles", ListAssignableRoles);
    }

    private static async Task<IResult> ListMemberships(
        Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null)
            return Results.Unauthorized();

        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "MEMBERSHIPS_READ", ct))
            return Results.Forbid();

        await using var cmd = new NpgsqlCommand("""
            SELECT m.user_id, m.role_code, r.display_name, m.is_active, m.created_at
              FROM company_memberships m
              JOIN company_roles r ON r.role_code=m.role_code
             WHERE m.tenant_id=@tenant AND m.company_id=@company
             ORDER BY m.is_active DESC, r.display_name, m.user_id
             LIMIT 1000
            """, c, tx);
        cmd.Parameters.AddWithValue("tenant", tenant);
        cmd.Parameters.AddWithValue("company", companyId);

        var rows = new List<object>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                rows.Add(new
                {
                    userId = reader.GetGuid(0),
                    roleCode = reader.GetString(1),
                    roleName = reader.GetString(2),
                    isActive = reader.GetBoolean(3),
                    createdAt = reader.GetFieldValue<DateTimeOffset>(4)
                });
        }

        await tx.CommitAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> ListAssignableRoles(
        Guid companyId, ClaimsPrincipal user, NpgsqlDataSource? ds, CancellationToken ct)
    {
        if (!TryIdentity(user, out var tenant, out var actor) || ds is null)
            return Results.Unauthorized();

        await using var c = await ds.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await SetTenant(c, tx, tenant, ct);
        if (!await AuthorizationQueries.HasPermission(c, tx, tenant, companyId, actor, "MEMBERSHIPS_READ", ct))
            return Results.Forbid();

        await using var cmd = new NpgsqlCommand("""
            SELECT role_code, display_name, description
              FROM company_roles
             WHERE is_active=true AND role_code <> 'FINANCE_ADMIN'
             ORDER BY display_name, role_code
            """, c, tx);
        var rows = new List<object>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                rows.Add(new { code = reader.GetString(0), name = reader.GetString(1), description = reader.GetString(2) });
        }

        await tx.CommitAsync(ct);
        return Results.Ok(rows);
    }

    private static bool TryIdentity(ClaimsPrincipal principal, out Guid tenant, out Guid actor)
    {
        tenant = Guid.Empty;
        actor = Guid.Empty;
        return Guid.TryParse(principal.FindFirst("tenant_id")?.Value, out tenant) && tenant != Guid.Empty &&
            Guid.TryParse(principal.FindFirst("sub")?.Value ??
                principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out actor) && actor != Guid.Empty;
    }

    private static async Task SetTenant(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid tenant, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)", c, tx);
        cmd.Parameters.AddWithValue("tenant", tenant.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
