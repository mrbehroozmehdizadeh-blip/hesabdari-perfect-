using System.Security.Claims;
using Npgsql;

public static class ProductionQualityMaintenanceEndpoints
{
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/production").RequireAuthorization();
  g.MapGet("/finished-goods-receipts",ListReceipts);
  g.MapGet("/quality-inspections",ListQuality);
  g.MapPost("/quality-inspections",CreateQuality);
  g.MapGet("/maintenance-dimensions",ListMaintenanceDimensions);
  g.MapGet("/maintenance-orders",ListMaintenance);
  g.MapPost("/maintenance-orders",CreateMaintenance);
  g.MapPost("/maintenance-orders/{orderId:guid}/start",StartMaintenance);
  g.MapPost("/maintenance-orders/{orderId:guid}/complete",CompleteMaintenance);
  g.MapPost("/maintenance-orders/{orderId:guid}/cancel",CancelMaintenance);
 }
 static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor)
 {
  tenant=Guid.Empty;actor=Guid.Empty;
  return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&
   Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);
 }
 static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);
  q.Parameters.AddWithValue("tenant",tenant.ToString());await q.ExecuteNonQueryAsync(ct);
 }
 static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);
  q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",company);q.Parameters.AddWithValue("a",actor);q.Parameters.AddWithValue("type",type);q.Parameters.AddWithValue("entity",entity);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await q.ExecuteNonQueryAsync(ct);
 }
 static async Task<IResult> ListReceipts(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_QUALITY_READ",ct))return Results.Forbid();
  var rows=new List<object>();await using(var q=new NpgsqlCommand("""
   SELECT r.id,r.production_order_id,o.order_number,r.finished_item_id,i.item_code,i.item_name,
          r.warehouse_id,w.warehouse_name,r.good_quantity::text,r.scrap_quantity::text,
          r.provisional_unit_cost::text,r.received_at
     FROM production_finished_goods_receipts r
     JOIN production_orders o ON o.tenant_id=r.tenant_id AND o.company_id=r.company_id AND o.id=r.production_order_id
     JOIN inventory_items i ON i.tenant_id=r.tenant_id AND i.company_id=r.company_id AND i.id=r.finished_item_id
     JOIN inventory_warehouses w ON w.tenant_id=r.tenant_id AND w.company_id=r.company_id AND w.id=r.warehouse_id
    WHERE r.tenant_id=@t AND r.company_id=@c ORDER BY r.received_at DESC LIMIT 500
   """,c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),productionOrderId=r.GetGuid(1),orderNumber=r.GetString(2),itemId=r.GetGuid(3),itemCode=r.GetString(4),itemName=r.GetString(5),warehouseId=r.GetGuid(6),warehouseName=r.GetString(7),goodQuantity=r.GetString(8),scrapQuantity=r.GetString(9),provisionalUnitCost=r.GetString(10),receivedAt=r.GetDateTime(11)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 static async Task<IResult> ListQuality(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_QUALITY_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("""
   SELECT x.id,x.receipt_id,x.inspection_number,x.inspection_type,x.inspected_at,
          x.inspected_quantity::text,x.accepted_quantity::text,x.rejected_quantity::text,
          x.result_status,x.defect_code,x.notes,x.inspected_by,r.production_order_id,
          r.finished_item_id,i.item_code,i.item_name
     FROM production_quality_inspections x
     JOIN production_finished_goods_receipts r ON r.tenant_id=x.tenant_id AND r.company_id=x.company_id AND r.id=x.receipt_id
     JOIN inventory_items i ON i.tenant_id=r.tenant_id AND i.company_id=r.company_id AND i.id=r.finished_item_id
    WHERE x.tenant_id=@t AND x.company_id=@c
    ORDER BY x.inspected_at DESC,x.id DESC LIMIT 500
   """,c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),receiptId=r.GetGuid(1),number=r.GetString(2),type=r.GetString(3),inspectedAt=r.GetDateTime(4),inspectedQuantity=r.GetString(5),acceptedQuantity=r.GetString(6),rejectedQuantity=r.GetString(7),status=r.GetString(8),defectCode=r.GetString(9),notes=r.GetString(10),inspectedBy=r.GetGuid(11),productionOrderId=r.GetGuid(12),finishedItemId=r.GetGuid(13),itemCode=r.GetString(14),itemName=r.GetString(15)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 static async Task<IResult> CreateQuality(Guid companyId,QualityInspectionInput x,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  var number=x.Number?.Trim();var type=x.Type?.Trim().ToUpperInvariant();var status=x.Status?.Trim().ToUpperInvariant();var defect=x.DefectCode?.Trim()??"";var notes=x.Notes?.Trim()??"";
  if(x.ReceiptId==Guid.Empty||string.IsNullOrWhiteSpace(number)||number.Length>60||type is not("IN_PROCESS" or "FINAL")||status is not("PASS" or "FAIL" or "PARTIAL")||x.InspectedQuantity<=0||x.AcceptedQuantity<0||x.RejectedQuantity<0||x.AcceptedQuantity+x.RejectedQuantity!=x.InspectedQuantity||defect.Length>80||notes.Length>1000)
   return Results.BadRequest(new{error="مشخصات بازرسی و مقادیر پذیرفته/مردود معتبر نیستند."});
  if((status=="PASS"&&(x.RejectedQuantity!=0||x.AcceptedQuantity!=x.InspectedQuantity))||(status=="FAIL"&&(x.AcceptedQuantity!=0||x.RejectedQuantity!=x.InspectedQuantity))||(status=="PARTIAL"&&(x.AcceptedQuantity<=0||x.RejectedQuantity<=0)))
   return Results.BadRequest(new{error="وضعیت نتیجه با مقادیر پذیرفته و مردود سازگار نیست."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_QUALITY_MANAGE",ct))return Results.Forbid();
  var id=Guid.NewGuid();
  try
  {
   await using var q=new NpgsqlCommand("INSERT INTO production_quality_inspections(id,tenant_id,company_id,receipt_id,inspection_number,inspection_type,inspected_quantity,accepted_quantity,rejected_quantity,result_status,defect_code,notes,inspected_by) VALUES(@id,@t,@c,@receipt,@number,@type,@inspected,@accepted,@rejected,@status,@defect,@notes,@actor)",c,tx);
   q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("receipt",x.ReceiptId);q.Parameters.AddWithValue("number",number!);q.Parameters.AddWithValue("type",type!);q.Parameters.AddWithValue("inspected",x.InspectedQuantity);q.Parameters.AddWithValue("accepted",x.AcceptedQuantity);q.Parameters.AddWithValue("rejected",x.RejectedQuantity);q.Parameters.AddWithValue("status",status!);q.Parameters.AddWithValue("defect",defect);q.Parameters.AddWithValue("notes",notes);q.Parameters.AddWithValue("actor",a);await q.ExecuteNonQueryAsync(ct);
  }
  catch(PostgresException e) when(e.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.RaiseException or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.CheckViolation)
  {return Results.Conflict(new{error="بازرسی تکراری است، رسید معتبر نیست یا مقدار بازرسی از مقدار رسید بیشتر شده است."});}
  await Audit(c,tx,t,companyId,a,"PRODUCTION_QUALITY_INSPECTION_CREATED","PRODUCTION_QUALITY_INSPECTION",id,new{x.ReceiptId,number,type,status,x.InspectedQuantity,x.AcceptedQuantity,x.RejectedQuantity},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/production/quality-inspections/{id}",new{id,number,status});
 }
 static async Task<IResult> ListMaintenanceDimensions(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"EQUIPMENT_MAINTENANCE_READ",ct))return Results.Forbid();
  var centers=new List<object>();await using(var q=new NpgsqlCommand("SELECT id,center_code,center_name FROM cost_centers WHERE tenant_id=@t AND company_id=@c AND is_active ORDER BY center_code",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))centers.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2)});}
  var elements=new List<object>();await using(var q=new NpgsqlCommand("SELECT id,element_code,element_name,element_type FROM cost_elements WHERE tenant_id=@t AND company_id=@c AND is_active ORDER BY element_code",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))elements.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),type=r.GetString(3)});}
  await tx.CommitAsync(ct);return Results.Ok(new{costCenters=centers,costElements=elements});
 }
 static async Task<IResult> ListMaintenance(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"EQUIPMENT_MAINTENANCE_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("""
   SELECT m.id,m.order_number,m.asset_id,a.asset_code,a.asset_name,m.maintenance_type,m.order_status,
          m.scheduled_start,m.scheduled_end,m.actual_start,m.actual_end,m.downtime_hours::text,
          m.labor_cost::text,m.material_cost::text,m.external_cost::text,m.description,m.cost_center_id,cc.center_code,cc.center_name,m.cost_element_id,ce.element_code,ce.element_name
     FROM equipment_maintenance_orders m
     JOIN fixed_assets a ON a.tenant_id=m.tenant_id AND a.company_id=m.company_id AND a.id=m.asset_id
     LEFT JOIN cost_centers cc ON cc.tenant_id=m.tenant_id AND cc.company_id=m.company_id AND cc.id=m.cost_center_id
     LEFT JOIN cost_elements ce ON ce.tenant_id=m.tenant_id AND ce.company_id=m.company_id AND ce.id=m.cost_element_id
    WHERE m.tenant_id=@t AND m.company_id=@c ORDER BY m.scheduled_start DESC,m.order_number
   """,c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),number=r.GetString(1),assetId=r.GetGuid(2),assetCode=r.GetString(3),assetName=r.GetString(4),type=r.GetString(5),status=r.GetString(6),scheduledStart=r.GetFieldValue<DateOnly>(7),scheduledEnd=r.GetFieldValue<DateOnly>(8),actualStart=r.IsDBNull(9)?null:(DateTime?)r.GetDateTime(9),actualEnd=r.IsDBNull(10)?null:(DateTime?)r.GetDateTime(10),downtimeHours=r.GetString(11),laborCost=r.GetString(12),materialCost=r.GetString(13),externalCost=r.GetString(14),description=r.GetString(15),costCenterId=r.IsDBNull(16)?null:(Guid?)r.GetGuid(16),costCenterCode=r.IsDBNull(17)?null:r.GetString(17),costCenterName=r.IsDBNull(18)?null:r.GetString(18),costElementId=r.IsDBNull(19)?null:(Guid?)r.GetGuid(19),costElementCode=r.IsDBNull(20)?null:r.GetString(20),costElementName=r.IsDBNull(21)?null:r.GetString(21)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 static async Task<IResult> CreateMaintenance(Guid companyId,MaintenanceOrderInput x,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  var number=x.Number?.Trim();var type=x.Type?.Trim().ToUpperInvariant();var description=x.Description?.Trim()??"";
  if(x.AssetId==Guid.Empty||x.CostCenterId==Guid.Empty||x.CostElementId==Guid.Empty||string.IsNullOrWhiteSpace(number)||number.Length>60||type is not("PREVENTIVE" or "CORRECTIVE")||x.ScheduledEnd<x.ScheduledStart||description.Length>1000)
   return Results.BadRequest(new{error="مشخصات دستورکار و بازه برنامه‌ریزی معتبر نیست."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"EQUIPMENT_MAINTENANCE_MANAGE",ct))return Results.Forbid();
  var id=Guid.NewGuid();
  try
  {
   await using var q=new NpgsqlCommand("INSERT INTO equipment_maintenance_orders(id,tenant_id,company_id,asset_id,order_number,maintenance_type,scheduled_start,scheduled_end,description,cost_center_id,cost_element_id,created_by) SELECT @id,@t,@c,a.id,@number,@type,@start,@end,@description,cc.id,ce.id,@actor FROM fixed_assets a JOIN cost_centers cc ON cc.tenant_id=a.tenant_id AND cc.company_id=a.company_id AND cc.id=@center AND cc.is_active JOIN cost_elements ce ON ce.tenant_id=a.tenant_id AND ce.company_id=a.company_id AND ce.id=@element AND ce.is_active WHERE a.tenant_id=@t AND a.company_id=@c AND a.id=@asset AND a.asset_status='ACTIVE'",c,tx);
   q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("asset",x.AssetId);q.Parameters.AddWithValue("center",x.CostCenterId);q.Parameters.AddWithValue("element",x.CostElementId);q.Parameters.AddWithValue("number",number!);q.Parameters.AddWithValue("type",type!);q.Parameters.AddWithValue("start",x.ScheduledStart);q.Parameters.AddWithValue("end",x.ScheduledEnd);q.Parameters.AddWithValue("description",description);q.Parameters.AddWithValue("actor",a);if(await q.ExecuteNonQueryAsync(ct)!=1)return Results.BadRequest(new{error="دارایی، مرکز هزینه یا عنصر هزینه فعال متعلق به این شرکت یافت نشد."});
  }
  catch(PostgresException e) when(e.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.RaiseException)
  {return Results.Conflict(new{error="شماره دستورکار تکراری است یا ابعاد هزینه/دارایی انتخاب‌شده معتبر نیست."});}
  await Audit(c,tx,t,companyId,a,"EQUIPMENT_MAINTENANCE_CREATED","EQUIPMENT_MAINTENANCE_ORDER",id,new{x.AssetId,x.CostCenterId,x.CostElementId,number,type,x.ScheduledStart,x.ScheduledEnd},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/production/maintenance-orders/{id}",new{id,number,status="PLANNED"});
 }
 static Task<IResult> StartMaintenance(Guid companyId,Guid orderId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
  =>ChangeMaintenance(companyId,orderId,"START",null,user,ds,ct);
 static Task<IResult> CancelMaintenance(Guid companyId,Guid orderId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
  =>ChangeMaintenance(companyId,orderId,"CANCEL",null,user,ds,ct);
 static Task<IResult> CompleteMaintenance(Guid companyId,Guid orderId,MaintenanceCompletionInput x,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
  =>ChangeMaintenance(companyId,orderId,"COMPLETE",x,user,ds,ct);
 static async Task<IResult> ChangeMaintenance(Guid companyId,Guid orderId,string action,MaintenanceCompletionInput? x,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  if(action=="COMPLETE"&&(x is null||x.DowntimeHours<0||x.LaborCost<0||x.MaterialCost<0||x.ExternalCost<0))return Results.BadRequest(new{error="هزینه‌ها و ساعات توقف باید نامنفی باشند."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"EQUIPMENT_MAINTENANCE_MANAGE",ct))return Results.Forbid();
  string sql=action switch{
   "START"=>"UPDATE equipment_maintenance_orders SET order_status='IN_PROGRESS',actual_start=now(),started_by=@actor WHERE tenant_id=@t AND company_id=@c AND id=@id AND order_status='PLANNED' RETURNING order_number",
   "CANCEL"=>"UPDATE equipment_maintenance_orders SET order_status='CANCELLED',cancelled_by=@actor WHERE tenant_id=@t AND company_id=@c AND id=@id AND order_status='PLANNED' RETURNING order_number",
   _=>"UPDATE equipment_maintenance_orders SET order_status='COMPLETED',actual_end=now(),completed_by=@actor,completed_at=now(),downtime_hours=@downtime,labor_cost=@labor,material_cost=@material,external_cost=@external WHERE tenant_id=@t AND company_id=@c AND id=@id AND order_status='IN_PROGRESS' RETURNING order_number"};
  string? number;
  await using(var q=new NpgsqlCommand(sql,c,tx)){
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",orderId);q.Parameters.AddWithValue("actor",a);
   q.Parameters.AddWithValue("downtime",(object?)x?.DowntimeHours??0m);q.Parameters.AddWithValue("labor",(object?)x?.LaborCost??0m);q.Parameters.AddWithValue("material",(object?)x?.MaterialCost??0m);q.Parameters.AddWithValue("external",(object?)x?.ExternalCost??0m);
   number=await q.ExecuteScalarAsync(ct) as string;
  }
  if(number is null)return Results.Conflict(new{error="وضعیت فعلی دستورکار اجازه این عملیات را نمی‌دهد."});
  await Audit(c,tx,t,companyId,a,"EQUIPMENT_MAINTENANCE_"+action,"EQUIPMENT_MAINTENANCE_ORDER",orderId,new{number,action,x?.DowntimeHours,x?.LaborCost,x?.MaterialCost,x?.ExternalCost},ct);
  await tx.CommitAsync(ct);return Results.Ok(new{id=orderId,number,status=action=="START"?"IN_PROGRESS":action=="COMPLETE"?"COMPLETED":"CANCELLED"});
 }
}
public sealed record QualityInspectionInput(Guid ReceiptId,string? Number,string? Type,decimal InspectedQuantity,decimal AcceptedQuantity,decimal RejectedQuantity,string? Status,string? DefectCode,string? Notes);
public sealed record MaintenanceOrderInput(Guid AssetId,string? Number,string? Type,Guid CostCenterId,Guid CostElementId,DateOnly ScheduledStart,DateOnly ScheduledEnd,string? Description);
public sealed record MaintenanceCompletionInput(decimal DowntimeHours,decimal LaborCost,decimal MaterialCost,decimal ExternalCost);
