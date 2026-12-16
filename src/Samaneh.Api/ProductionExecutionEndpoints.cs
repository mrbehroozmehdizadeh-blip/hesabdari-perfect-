using System.Security.Claims;
using Npgsql;

public static class ProductionExecutionEndpoints
{
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/production/executions").RequireAuthorization();
  g.MapGet("/",List);
  g.MapPost("/orders/{orderId:guid}/start",Start);
  g.MapPost("/{executionId:guid}/pause",Pause);
  g.MapPost("/{executionId:guid}/resume",Resume);
 }
 private static bool Identity(ClaimsPrincipal p,out Guid t,out Guid a)
 {t=Guid.Empty;a=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out t)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out a);}
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,CancellationToken ct)
 {await using var q=new NpgsqlCommand("SELECT set_config('app.tenant_id',@t,true)",c,tx);q.Parameters.AddWithValue("t",t.ToString());await q.ExecuteNonQueryAsync(ct);}
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid company,Guid actor,string type,Guid id,object payload,CancellationToken ct)
 {await using var q=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,'PRODUCTION_EXECUTION',@id,@payload::jsonb)",c,tx);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",company);q.Parameters.AddWithValue("a",actor);q.Parameters.AddWithValue("type",type);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await q.ExecuteNonQueryAsync(ct);}
 private static async Task<IResult> List(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_EXECUTION_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("""
   SELECT r.id,r.production_order_id,o.order_number,r.execution_number,r.execution_status,
          r.started_at,r.started_by,r.last_resumed_at,r.paused_at,r.paused_by
     FROM production_execution_runs r JOIN production_orders o
       ON o.tenant_id=r.tenant_id AND o.company_id=r.company_id AND o.id=r.production_order_id
    WHERE r.tenant_id=@t AND r.company_id=@c ORDER BY r.started_at DESC LIMIT 500
   """,c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),productionOrderId=r.GetGuid(1),orderNumber=r.GetString(2),executionNumber=r.GetString(3),status=r.GetString(4),startedAt=r.GetDateTime(5),startedBy=r.GetGuid(6),lastResumedAt=r.IsDBNull(7)?null:(DateTime?)r.GetDateTime(7),pausedAt=r.IsDBNull(8)?null:(DateTime?)r.GetDateTime(8),pausedBy=r.IsDBNull(9)?null:(Guid?)r.GetGuid(9)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> Start(Guid companyId,Guid orderId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_EXECUTION_MANAGE",ct))return Results.Forbid();
  string status;string number;int materialCount;int activeReservations;
  await using(var q=new NpgsqlCommand("SELECT order_status,order_number FROM production_orders WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",orderId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();status=r.GetString(0);number=r.GetString(1);}
  if(status!="RELEASED")return Results.Conflict(new{error="فقط سفارش تولید آزادشده قابل شروع است."});
  await using(var q=new NpgsqlCommand("SELECT count(*) FROM production_order_materials WHERE tenant_id=@t AND company_id=@c AND production_order_id=@id",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",orderId);materialCount=Convert.ToInt32(await q.ExecuteScalarAsync(ct));}
  await using(var q=new NpgsqlCommand("SELECT count(*) FROM production_reservations WHERE tenant_id=@t AND company_id=@c AND production_order_id=@id AND reservation_status='ACTIVE'",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",orderId);activeReservations=Convert.ToInt32(await q.ExecuteScalarAsync(ct));}
  if(materialCount==0||activeReservations!=materialCount)return Results.Conflict(new{error="تمام مواد اولیه سفارش باید پیش از شروع تولید رزرو فعال داشته باشند."});
  var id=Guid.NewGuid();var executionNumber="EXE-"+number;
  try
  {
   await using(var q=new NpgsqlCommand("INSERT INTO production_execution_runs(id,tenant_id,company_id,production_order_id,execution_number,started_by) VALUES(@id,@t,@c,@order,@number,@actor)",c,tx))
   {q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("order",orderId);q.Parameters.AddWithValue("number",executionNumber);q.Parameters.AddWithValue("actor",a);await q.ExecuteNonQueryAsync(ct);}
   await using(var q=new NpgsqlCommand("INSERT INTO production_execution_events(tenant_id,company_id,execution_run_id,event_type,actor_id,payload) VALUES(@t,@c,@id,'STARTED',@actor,jsonb_build_object('orderNumber',@number))",c,tx))
   {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("actor",a);q.Parameters.AddWithValue("number",number);await q.ExecuteNonQueryAsync(ct);}
  }
  catch(PostgresException e)when(e.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="برای این سفارش قبلاً اجرای تولید آغاز شده است."});}
  await Audit(c,tx,t,companyId,a,"PRODUCTION_EXECUTION_STARTED",id,new{orderId,executionNumber},ct);await tx.CommitAsync(ct);
  return Results.Created($"/api/companies/{companyId}/production/executions/{id}",new{id,orderId,executionNumber,status="RUNNING"});
 }
 private static async Task<IResult> Transition(Guid companyId,Guid executionId,bool resume,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_EXECUTION_MANAGE",ct))return Results.Forbid();
  string status;Guid orderId;
  await using(var q=new NpgsqlCommand("SELECT execution_status,production_order_id FROM production_execution_runs WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",executionId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();status=r.GetString(0);orderId=r.GetGuid(1);}
  var expected=resume?"PAUSED":"RUNNING";if(status!=expected)return Results.Conflict(new{error=resume?"فقط اجرای متوقف‌شده قابل ازسرگیری است.":"فقط اجرای در حال انجام قابل توقف موقت است."});
  var next=resume?"RUNNING":"PAUSED";var eventType=resume?"RESUMED":"PAUSED";
  var sql=resume?"UPDATE production_execution_runs SET execution_status='RUNNING',last_resumed_by=@actor,last_resumed_at=now(),paused_by=NULL,paused_at=NULL WHERE tenant_id=@t AND company_id=@c AND id=@id":"UPDATE production_execution_runs SET execution_status='PAUSED',paused_by=@actor,paused_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id";
  await using(var q=new NpgsqlCommand(sql,c,tx)){q.Parameters.AddWithValue("actor",a);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",executionId);await q.ExecuteNonQueryAsync(ct);}
  await using(var q=new NpgsqlCommand("INSERT INTO production_execution_events(tenant_id,company_id,execution_run_id,event_type,actor_id,payload) VALUES(@t,@c,@id,@event,@actor,jsonb_build_object('productionOrderId',@order))",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",executionId);q.Parameters.AddWithValue("event",eventType);q.Parameters.AddWithValue("actor",a);q.Parameters.AddWithValue("order",orderId);await q.ExecuteNonQueryAsync(ct);}
  await Audit(c,tx,t,companyId,a,"PRODUCTION_EXECUTION_"+eventType,executionId,new{orderId},ct);await tx.CommitAsync(ct);return Results.Ok(new{id=executionId,productionOrderId=orderId,status=next});
 }
 private static Task<IResult> Pause(Guid companyId,Guid executionId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>Transition(companyId,executionId,false,user,ds,ct);
 private static Task<IResult> Resume(Guid companyId,Guid executionId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>Transition(companyId,executionId,true,user,ds,ct);
}
