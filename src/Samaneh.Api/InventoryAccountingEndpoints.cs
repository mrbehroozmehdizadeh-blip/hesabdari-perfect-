using System.Security.Claims;
using Npgsql;

public static class InventoryAccountingEndpoints
{
 public static void Map(WebApplication app)
 {
  var group=app.MapGroup("/api/companies/{companyId:guid}/inventory/account-mappings").RequireAuthorization();
  group.MapGet("/",List);
  group.MapPut("/{role}",Upsert);
 }
 private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor)
 {
  tenant=Guid.Empty;actor=Guid.Empty;
  return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);
 }
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct)
 {await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
 private static async Task<IResult> List(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
  var rows=new List<object>();await using(var cmd=new NpgsqlCommand("""
   SELECT m.mapping_role,m.account_id,a.account_code,a.account_name,a.account_class
    FROM inventory_account_mappings m JOIN accounts a ON a.tenant_id=m.tenant_id AND a.company_id=m.company_id AND a.id=m.account_id
   WHERE m.tenant_id=@t AND m.company_id=@c ORDER BY m.mapping_role
   """,c,tx)){cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{role=r.GetString(0),accountId=r.GetGuid(1),accountCode=r.GetString(2),accountName=r.GetString(3),accountClass=r.GetString(4)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> Upsert(Guid companyId,string role,InventoryAccountMappingInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  role=role.Trim().ToUpperInvariant();var expected=role switch{"INVENTORY_ASSET"=>"ASSET","INVENTORY_RECEIPT_CLEARING"=>"LIABILITY","INVENTORY_COGS"=>"EXPENSE",_=>null};
  if(expected is null||input.AccountId==Guid.Empty)return Results.ValidationProblem(new Dictionary<string,string[]>{{"mapping",["نقش اتصال یا حساب انتخابی معتبر نیست."]}});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_MANAGE",ct))return Results.Forbid();
  await using(var check=new NpgsqlCommand("SELECT 1 FROM accounts WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active AND is_postable AND account_class=@class",c,tx))
  {check.Parameters.AddWithValue("t",tenant);check.Parameters.AddWithValue("c",companyId);check.Parameters.AddWithValue("id",input.AccountId);check.Parameters.AddWithValue("class",expected);if(await check.ExecuteScalarAsync(ct) is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"accountId",["حساب باید فعال، قابل ثبت و از طبقه صحیح باشد."]}});}
  var id=Guid.NewGuid();Guid mappingId;try{await using var cmd=new NpgsqlCommand("""
   INSERT INTO inventory_account_mappings(id,tenant_id,company_id,mapping_role,account_id,created_by,updated_by)
   VALUES(@id,@t,@c,@role,@account,@actor,@actor)
   ON CONFLICT(tenant_id,company_id,mapping_role) DO UPDATE SET account_id=EXCLUDED.account_id,updated_by=EXCLUDED.updated_by,updated_at=now() RETURNING id
   """,c,tx);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("role",role);cmd.Parameters.AddWithValue("account",input.AccountId);cmd.Parameters.AddWithValue("actor",actor);mappingId=(Guid)(await cmd.ExecuteScalarAsync(ct)??throw new InvalidOperationException("Inventory account mapping returned no id."));}
  catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="این حساب قبلاً برای نقش دیگری در اتصال انبار استفاده شده است."});}
  await using(var audit=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,'INVENTORY_ACCOUNT_MAPPING_CHANGED','INVENTORY_ACCOUNT_MAPPING',@id,jsonb_build_object('role',@role,'accountId',@account))",c,tx))
  {audit.Parameters.AddWithValue("t",tenant);audit.Parameters.AddWithValue("c",companyId);audit.Parameters.AddWithValue("a",actor);audit.Parameters.AddWithValue("id",mappingId);audit.Parameters.AddWithValue("role",role);audit.Parameters.AddWithValue("account",input.AccountId);await audit.ExecuteNonQueryAsync(ct);}
  await tx.CommitAsync(ct);return Results.Ok(new{role,accountId=input.AccountId});
 }
}
public sealed record InventoryAccountMappingInput(Guid AccountId);
