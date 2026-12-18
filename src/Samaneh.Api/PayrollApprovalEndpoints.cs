using System.Security.Claims;
using Npgsql;

public static class PayrollApprovalEndpoints
{
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/payroll").RequireAuthorization();
  g.MapPost("/runs/{runId:guid}/approve",Approve);
 }
 private static bool Identity(ClaimsPrincipal p,out Guid t,out Guid a)
 {
  t=Guid.Empty;a=Guid.Empty;
  return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out t)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out a);
 }
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("SELECT set_config('app.tenant_id',@t,true)",c,tx);
  q.Parameters.AddWithValue("t",t.ToString());await q.ExecuteNonQueryAsync(ct);
 }
 private static async Task<IResult> Approve(Guid companyId,Guid runId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
  await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PAYROLL_MANAGE",ct))return Results.Forbid();
  Guid maker;string status;Guid period;string number;
  await using(var q=new NpgsqlCommand("""
   SELECT r.created_by,r.run_status,r.payroll_period_id,r.run_number
     FROM payroll_runs r
    WHERE r.tenant_id=@t AND r.company_id=@c AND r.id=@id
    FOR UPDATE
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",runId);
   await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();
   maker=r.GetGuid(0);status=r.GetString(1);period=r.GetGuid(2);number=r.GetString(3);
  }
  if(maker==actor)return Results.Conflict(new{error="تأییدکننده نمی‌تواند همان ایجادکننده محاسبه حقوق باشد."});
  if(status!="CALCULATED")return Results.Conflict(new{error="فقط اجرای محاسبه‌شده و تأییدنشده قابل تأیید است."});
  await using(var q=new NpgsqlCommand("""
   SELECT p.period_status,f.period_status
     FROM payroll_periods p JOIN fiscal_periods f
       ON f.tenant_id=p.tenant_id AND f.company_id=p.company_id AND f.id=p.fiscal_period_id
    WHERE p.tenant_id=@t AND p.company_id=@c AND p.id=@p
    FOR UPDATE OF p,f
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("p",period);
   await using var r=await q.ExecuteReaderAsync(ct);
   if(!await r.ReadAsync(ct)||r.GetString(0)!="OPEN"||r.GetString(1)!="OPEN")
    return Results.Conflict(new{error="تأیید حقوق فقط در دوره حقوق و دوره مالی باز مجاز است."});
  }
  await using(var q=new NpgsqlCommand("""
   UPDATE payroll_runs SET run_status='APPROVED',approved_by=@actor,approved_at=now()
    WHERE tenant_id=@t AND company_id=@c AND id=@id AND run_status='CALCULATED'
   """,c,tx))
  {
   q.Parameters.AddWithValue("actor",actor);q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",runId);
   if(await q.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new{error="وضعیت اجرای حقوق هم‌زمان تغییر کرده است."});
  }
  await using(var q=new NpgsqlCommand("""
   INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
   VALUES(@t,@c,@actor,'PAYROLL_RUN_APPROVED','PAYROLL_RUN',@id,jsonb_build_object('runNumber',@number,'maker',@maker))
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("actor",actor);q.Parameters.AddWithValue("id",runId);q.Parameters.AddWithValue("number",number);q.Parameters.AddWithValue("maker",maker);
   await q.ExecuteNonQueryAsync(ct);
  }
  await tx.CommitAsync(ct);
  return Results.Ok(new{id=runId,number,status="APPROVED",approvedBy=actor});
 }
}