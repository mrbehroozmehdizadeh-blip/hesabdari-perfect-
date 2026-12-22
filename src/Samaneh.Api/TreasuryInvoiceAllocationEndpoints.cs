using System.Globalization;
using System.Security.Claims;
using Npgsql;

public static class TreasuryInvoiceAllocationEndpoints
{
 public static void Map(WebApplication app)
 {
  var group=app.MapGroup("/api/companies/{companyId:guid}/invoices").RequireAuthorization();
  group.MapPost("/{invoiceId:guid}/instrument-allocations",Allocate);
  group.MapGet("/{invoiceId:guid}/instrument-allocations",List);
 }
 private static async Task<IResult> Allocate(Guid companyId,Guid invoiceId,CreateInstrumentAllocation input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  if(input.InstrumentId==Guid.Empty||!decimal.TryParse(input.Amount,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount)||amount<=0||amount!=decimal.Round(amount,8))
   return Results.ValidationProblem(new Dictionary<string,string[]>{{"allocation",["شناسه چک و مبلغ معتبر الزامی است."]}});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICE_SETTLEMENTS_MANAGE",ct)||
     !await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_MANAGE",ct))return Results.Forbid();
  try{
   var settlementId=Guid.NewGuid();
   await using(var settlement=new NpgsqlCommand("""
    INSERT INTO invoice_settlements(id,tenant_id,company_id,invoice_id,settlement_date,amount,reference,description,created_by)
    SELECT @sid,@t,@c,i.id,@date,@amount,@reference,@description,@actor
     FROM invoice_documents i WHERE i.tenant_id=@t AND i.company_id=@c AND i.id=@invoice
    RETURNING id
    """,c,tx)){
    settlement.Parameters.AddWithValue("sid",settlementId);settlement.Parameters.AddWithValue("t",tenant);settlement.Parameters.AddWithValue("c",companyId);
    settlement.Parameters.AddWithValue("invoice",invoiceId);settlement.Parameters.AddWithValue("date",input.SettlementDate);
    settlement.Parameters.AddWithValue("amount",amount);settlement.Parameters.AddWithValue("reference",input.Reference?.Trim()??"");
    settlement.Parameters.AddWithValue("description",input.Description?.Trim()??"تخصیص چک به فاکتور");
    settlement.Parameters.AddWithValue("actor",actor);
    if(await settlement.ExecuteScalarAsync(ct)is null)return Results.NotFound();
   }
   var allocationId=Guid.NewGuid();
   await using(var allocation=new NpgsqlCommand("""
    INSERT INTO treasury_instrument_invoice_allocations(id,tenant_id,company_id,instrument_id,invoice_id,settlement_id,amount,created_by)
    VALUES(@id,@t,@c,@instrument,@invoice,@settlement,@amount,@actor)
    """,c,tx)){
    allocation.Parameters.AddWithValue("id",allocationId);allocation.Parameters.AddWithValue("t",tenant);allocation.Parameters.AddWithValue("c",companyId);
    allocation.Parameters.AddWithValue("instrument",input.InstrumentId);allocation.Parameters.AddWithValue("invoice",invoiceId);
    allocation.Parameters.AddWithValue("settlement",settlementId);allocation.Parameters.AddWithValue("amount",amount);allocation.Parameters.AddWithValue("actor",actor);
    await allocation.ExecuteNonQueryAsync(ct);
   }
   await Audit(c,tx,tenant,companyId,actor,allocationId,new{invoiceId,input.InstrumentId,settlementId,amount=amount.ToString(CultureInfo.InvariantCulture),input.SettlementDate},ct);
   await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/invoices/{invoiceId}/instrument-allocations/{allocationId}",new{id=allocationId,invoiceId,instrumentId=input.InstrumentId,settlementId,amount=amount.ToString(CultureInfo.InvariantCulture)});
  }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.RaiseException||ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){
   return Results.Conflict(new{error="تخصیص با مانده فاکتور، مبلغ چک، طرف حساب، ارز، نوع یا وضعیت چک سازگار نیست."});
  }
 }
 private static async Task<IResult> List(Guid companyId,Guid invoiceId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct))return Results.Forbid();
  await using var cmd=new NpgsqlCommand("""
   SELECT a.id,a.instrument_id,x.instrument_number,x.instrument_type,a.settlement_id,a.amount::text,a.created_at,
          r.created_at,r.reason
    FROM treasury_instrument_invoice_allocations a
    JOIN treasury_instruments x ON x.tenant_id=a.tenant_id AND x.company_id=a.company_id AND x.id=a.instrument_id
    LEFT JOIN treasury_instrument_invoice_allocation_reversals r
      ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
   WHERE a.tenant_id=@t AND a.company_id=@c AND a.invoice_id=@invoice ORDER BY a.created_at,a.id
   """,c,tx);
  cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("invoice",invoiceId);
  var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))
   rows.Add(new{id=r.GetGuid(0),instrumentId=r.GetGuid(1),instrumentNumber=r.GetString(2),instrumentType=r.GetString(3),settlementId=r.GetGuid(4),amount=r.GetString(5),createdAt=r.GetDateTime(6),reversedAt=r.IsDBNull(7)?(DateTime?)null:r.GetDateTime(7),reversalReason=r.IsDBNull(8)?null:r.GetString(8)});
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,Guid id,object payload,CancellationToken ct){
  await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,'TREASURY_INVOICE_ALLOCATED','TREASURY_INVOICE_ALLOCATION',@id,@payload::jsonb)",c,tx);
  cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("id",id);
  cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
 }
}
public sealed record CreateInstrumentAllocation(Guid InstrumentId,DateOnly SettlementDate,string? Amount,string? Reference,string? Description);
