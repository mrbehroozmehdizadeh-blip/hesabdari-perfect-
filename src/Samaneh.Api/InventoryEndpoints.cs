using System.Security.Claims;
using Npgsql;

public static class InventoryEndpoints
{
 public static void Map(WebApplication app)
 {
  var group=app.MapGroup("/api/companies/{companyId:guid}/inventory").RequireAuthorization();
  group.MapGet("/",List);
  group.MapPost("/warehouses",CreateWarehouse);
  group.MapPost("/items",CreateItem);
  group.MapPost("/documents",CreateDocument);
  group.MapPost("/documents/{documentId:guid}/post",PostDocument);
  group.MapGet("/movements",Movements);
  group.MapGet("/items/{itemId:guid}/unit-conversions",ListUnitConversions);
  group.MapPost("/items/{itemId:guid}/unit-conversions",CreateUnitConversion);
  group.MapGet("/items/{itemId:guid}/lots",ListLots);
  group.MapGet("/items/{itemId:guid}/serials",ListSerials);
  group.MapPost("/items/{itemId:guid}/lots",CreateLot);
  group.MapPost("/items/{itemId:guid}/serials",CreateSerial);
  group.MapGet("/movements/{movementId:guid}/tracking",MovementTracking);
  group.MapPost("/movements/{movementId:guid}/tracking",AttachMovementTracking);
  group.MapPost("/movements/{movementId:guid}/tracking/complete",CompleteMovementTracking);
 }

 private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor)
 {
  tenant=Guid.Empty;actor=Guid.Empty;
  return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&
   Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);
 }
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct)
 {
  await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);
  cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);
 }

 private static async Task<IResult> ListUnitConversions(Guid companyId,Guid itemId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_UOM_CONVERSION_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("SELECT x.id,x.from_unit_code,x.to_unit_code,x.conversion_factor::text,x.effective_from,x.effective_to,x.source_reference,x.created_by,x.created_at FROM inventory_item_unit_conversions x JOIN inventory_items i ON i.tenant_id=x.tenant_id AND i.company_id=x.company_id AND i.id=x.item_id WHERE x.tenant_id=@t AND x.company_id=@c AND x.item_id=@item ORDER BY x.from_unit_code,x.effective_from DESC",c,tx))
  {q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("item",itemId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),fromUnitCode=r.GetString(1),stockUnitCode=r.GetString(2),conversionFactor=r.GetString(3),effectiveFrom=r.GetFieldValue<DateOnly>(4),effectiveTo=r.IsDBNull(5)?(DateOnly?)null:r.GetFieldValue<DateOnly>(5),sourceReference=r.GetString(6),createdBy=r.GetGuid(7),createdAt=r.GetDateTime(8)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> CreateUnitConversion(Guid companyId,Guid itemId,InventoryUnitConversionInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var from=(input.FromUnitCode??"").Trim().ToUpperInvariant();var reference=input.SourceReference?.Trim()??"";
  if(from.Length is <1 or >24||input.ConversionFactor<=0||input.ConversionFactor!=decimal.Round(input.ConversionFactor,12)||input.EffectiveFrom==default||(input.EffectiveTo.HasValue&&input.EffectiveTo.Value<=input.EffectiveFrom)||reference.Length is <1 or >160)
   return Results.BadRequest(new{error="واحد مبدأ، ضریب مثبت با حداکثر ۱۲ رقم اعشار، بازه اعتبار و مستند تبدیل معتبر الزامی است."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_UOM_CONVERSION_MANAGE",ct))return Results.Forbid();
  string? stockUnit;
  await using(var q=new NpgsqlCommand("SELECT unit_code FROM inventory_items WHERE tenant_id=@t AND company_id=@c AND id=@item AND is_active FOR KEY SHARE",c,tx))
  {q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("item",itemId);stockUnit=await q.ExecuteScalarAsync(ct) as string;}
  if(string.IsNullOrWhiteSpace(stockUnit))return Results.NotFound();
  if(string.Equals(from,stockUnit,StringComparison.OrdinalIgnoreCase))return Results.BadRequest(new{error="واحد مبدأ و واحد پایه کالا یکسان هستند و به ضریب تبدیل نیاز ندارند."});
  var id=Guid.NewGuid();
  try
  {
   await using(var q=new NpgsqlCommand("INSERT INTO inventory_item_unit_conversions(id,tenant_id,company_id,item_id,from_unit_code,to_unit_code,conversion_factor,effective_from,effective_to,source_reference,created_by) VALUES(@id,@t,@c,@item,@from,@to,@factor,@start,@end,@source,@actor)",c,tx))
   {q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("item",itemId);q.Parameters.AddWithValue("from",from);q.Parameters.AddWithValue("to",stockUnit);q.Parameters.AddWithValue("factor",input.ConversionFactor);q.Parameters.AddWithValue("start",input.EffectiveFrom);q.Parameters.AddWithValue("end",(object?)input.EffectiveTo??DBNull.Value);q.Parameters.AddWithValue("source",reference);q.Parameters.AddWithValue("actor",actor);await q.ExecuteNonQueryAsync(ct);}
  }
  catch(PostgresException e) when(e.SqlState==PostgresErrorCodes.UniqueViolation||e.SqlState=="P0001")
  {return Results.Conflict(new{error="بازه تبدیل با رکورد موجود تداخل دارد یا برای این کالا معتبر نیست؛ برای اصلاح، رکورد جدید با تاریخ اعتبار غیرمتداخل ثبت کنید."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_UOM_CONVERSION_CREATED","INVENTORY_ITEM_UOM_CONVERSION",id,new{itemId,fromUnitCode=from,toUnitCode=stockUnit,input.ConversionFactor,input.EffectiveFrom,input.EffectiveTo,reference},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/inventory/items/{itemId}/unit-conversions/{id}",new{id,itemId,fromUnitCode=from,toUnitCode=stockUnit,conversionFactor=input.ConversionFactor,effectiveFrom=input.EffectiveFrom,effectiveTo=input.EffectiveTo,sourceReference=reference});
 }

 private static async Task<IResult> ListLots(Guid companyId,Guid itemId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
  var rows=new List<object>();await using(var q=new NpgsqlCommand("SELECT id,lot_code,manufactured_on,expires_on,supplier_lot_code FROM inventory_lots WHERE tenant_id=@t AND company_id=@c AND item_id=@item ORDER BY lot_code",c,tx)){q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("item",itemId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),manufacturedOn=r.IsDBNull(2)?null:(DateOnly?)r.GetFieldValue<DateOnly>(2),expiresOn=r.IsDBNull(3)?null:(DateOnly?)r.GetFieldValue<DateOnly>(3),supplierLotCode=r.GetString(4)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> ListSerials(Guid companyId,Guid itemId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
  var rows=new List<object>();await using(var q=new NpgsqlCommand("SELECT id,serial_number,manufacturer_serial FROM inventory_serials WHERE tenant_id=@t AND company_id=@c AND item_id=@item ORDER BY serial_number",c,tx)){q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("item",itemId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),serialNumber=r.GetString(1),manufacturerSerial=r.GetString(2)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> CreateLot(Guid companyId,Guid itemId,InventoryLotInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var code=input.LotCode?.Trim();var supplier=input.SupplierLotCode?.Trim()??"";
  if(string.IsNullOrWhiteSpace(code)||code.Length>80||supplier.Length>80||(input.ExpiresOn.HasValue&&input.ManufacturedOn.HasValue&&input.ExpiresOn<input.ManufacturedOn))
   return Results.BadRequest(new{error="کد بچ و تاریخ‌های تولید/انقضا معتبر نیستند."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_MANAGE",ct))return Results.Forbid();
  await using(var check=new NpgsqlCommand("SELECT tracking_mode FROM inventory_items WHERE tenant_id=@t AND company_id=@c AND id=@item AND is_active FOR KEY SHARE",c,tx)){check.Parameters.AddWithValue("t",tenant);check.Parameters.AddWithValue("c",companyId);check.Parameters.AddWithValue("item",itemId);if((await check.ExecuteScalarAsync(ct) as string)!="LOT")return Results.BadRequest(new{error="کالا یافت نشد یا ردیابی آن از نوع بچ نیست."});}
  var id=Guid.NewGuid();try{await using var q=new NpgsqlCommand("INSERT INTO inventory_lots(id,tenant_id,company_id,item_id,lot_code,manufactured_on,expires_on,supplier_lot_code,created_by) VALUES(@id,@t,@c,@item,@code,@manufactured,@expires,@supplier,@actor)",c,tx);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("item",itemId);q.Parameters.AddWithValue("code",code!);q.Parameters.AddWithValue("manufactured",(object?)input.ManufacturedOn??DBNull.Value);q.Parameters.AddWithValue("expires",(object?)input.ExpiresOn??DBNull.Value);q.Parameters.AddWithValue("supplier",supplier);q.Parameters.AddWithValue("actor",actor);await q.ExecuteNonQueryAsync(ct);}catch(PostgresException e)when(e.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد بچ برای این کالا تکراری است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_LOT_CREATED","INVENTORY_LOT",id,new{itemId,code,input.ManufacturedOn,input.ExpiresOn,supplier},ct);await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/inventory/items/{itemId}/lots/{id}",new{id,itemId,lotCode=code});
 }
 private static async Task<IResult> CreateSerial(Guid companyId,Guid itemId,InventorySerialInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var serial=input.SerialNumber?.Trim();var manufacturer=input.ManufacturerSerial?.Trim()??"";
  if(string.IsNullOrWhiteSpace(serial)||serial.Length>120||manufacturer.Length>120)return Results.BadRequest(new{error="شماره سریال معتبر نیست."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_MANAGE",ct))return Results.Forbid();
  await using(var check=new NpgsqlCommand("SELECT tracking_mode FROM inventory_items WHERE tenant_id=@t AND company_id=@c AND id=@item AND is_active FOR KEY SHARE",c,tx)){check.Parameters.AddWithValue("t",tenant);check.Parameters.AddWithValue("c",companyId);check.Parameters.AddWithValue("item",itemId);if((await check.ExecuteScalarAsync(ct) as string)!="SERIAL")return Results.BadRequest(new{error="کالا یافت نشد یا ردیابی آن از نوع سریال نیست."});}
  var id=Guid.NewGuid();try{await using var q=new NpgsqlCommand("INSERT INTO inventory_serials(id,tenant_id,company_id,item_id,serial_number,manufacturer_serial,created_by) VALUES(@id,@t,@c,@item,@serial,@manufacturer,@actor)",c,tx);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("item",itemId);q.Parameters.AddWithValue("serial",serial!);q.Parameters.AddWithValue("manufacturer",manufacturer);q.Parameters.AddWithValue("actor",actor);await q.ExecuteNonQueryAsync(ct);}catch(PostgresException e)when(e.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره سریال برای این کالا تکراری است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_SERIAL_CREATED","INVENTORY_SERIAL",id,new{itemId,serial,manufacturer},ct);await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/inventory/items/{itemId}/serials/{id}",new{id,itemId,serialNumber=serial});
 }
 private static async Task<IResult> MovementTracking(Guid companyId,Guid movementId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
  var rows=new List<object>();await using(var q=new NpgsqlCommand("""
   SELECT x.id,x.item_id,x.quantity::text,l.lot_code,s.serial_number
     FROM inventory_movement_tracking x
     LEFT JOIN inventory_lots l ON l.tenant_id=x.tenant_id AND l.company_id=x.company_id AND l.id=x.lot_id
     LEFT JOIN inventory_serials s ON s.tenant_id=x.tenant_id AND s.company_id=x.company_id AND s.id=x.serial_id
    WHERE x.tenant_id=@t AND x.company_id=@c AND x.movement_id=@movement ORDER BY l.lot_code,s.serial_number
   """,c,tx)){q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("movement",movementId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),itemId=r.GetGuid(1),quantity=r.GetString(2),lotCode=r.IsDBNull(3)?null:r.GetString(3),serialNumber=r.IsDBNull(4)?null:r.GetString(4)});}
  bool complete;await using(var q=new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM inventory_movement_tracking_completions WHERE tenant_id=@t AND company_id=@c AND movement_id=@movement)",c,tx)){q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("movement",movementId);complete=(bool)(await q.ExecuteScalarAsync(ct)??false);}
  await tx.CommitAsync(ct);return Results.Ok(new{rows,isComplete=complete});
 }
 private static async Task<IResult> CompleteMovementTracking(Guid companyId,Guid movementId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_DOCUMENTS_POST",ct))return Results.Forbid();
  Guid itemId;decimal movementQuantity;string mode;
  await using(var q=new NpgsqlCommand("SELECT m.item_id,abs(m.quantity_delta),i.tracking_mode FROM inventory_stock_movements m JOIN inventory_items i ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.item_id WHERE m.tenant_id=@t AND m.company_id=@c AND m.id=@movement FOR UPDATE OF m",c,tx))
  {q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("movement",movementId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();itemId=r.GetGuid(0);movementQuantity=r.GetDecimal(1);mode=r.GetString(2);}
  if(mode=="NONE")return Results.Conflict(new{error="این کالا سیاست ردیابی بچ یا سریال ندارد."});
  decimal tracked;await using(var q=new NpgsqlCommand("SELECT coalesce(sum(quantity),0) FROM inventory_movement_tracking WHERE tenant_id=@t AND company_id=@c AND movement_id=@movement AND item_id=@item",c,tx)){q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("movement",movementId);q.Parameters.AddWithValue("item",itemId);tracked=(decimal)(await q.ExecuteScalarAsync(ct)??0m);}
  if(tracked!=movementQuantity)return Results.Conflict(new{error="مجموع مقدار بچ‌ها یا سریال‌های متصل باید دقیقاً با مقدار گردش انبار برابر باشد.",movementQuantity,trackedQuantity=tracked});
  var id=Guid.NewGuid();try{await using var q=new NpgsqlCommand("INSERT INTO inventory_movement_tracking_completions(id,tenant_id,company_id,movement_id,item_id,completed_by) VALUES(@id,@t,@c,@movement,@item,@actor)",c,tx);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("movement",movementId);q.Parameters.AddWithValue("item",itemId);q.Parameters.AddWithValue("actor",actor);await q.ExecuteNonQueryAsync(ct);}catch(PostgresException e)when(e.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="ردیابی این گردش قبلاً نهایی شده است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_MOVEMENT_TRACEABILITY_COMPLETED","INVENTORY_STOCK_MOVEMENT",movementId,new{itemId,mode,movementQuantity,tracked},ct);await tx.CommitAsync(ct);return Results.Ok(new{id,movementId,itemId,status="COMPLETE",quantity=tracked});
 }
 private static async Task<IResult> AttachMovementTracking(Guid companyId,Guid movementId,InventoryMovementTrackingInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  if((input.LotId.HasValue==input.SerialId.HasValue)||input.Quantity<=0)return Results.BadRequest(new{error="دقیقاً یکی از شناسه بچ یا سریال و مقدار مثبت الزامی است."});
  if(input.SerialId.HasValue&&input.Quantity!=1)return Results.BadRequest(new{error="مقدار ردیابی هر شماره سریال باید دقیقاً یک واحد باشد."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_DOCUMENTS_POST",ct))return Results.Forbid();
  Guid itemId;await using(var check=new NpgsqlCommand("SELECT item_id FROM inventory_stock_movements WHERE tenant_id=@t AND company_id=@c AND id=@movement FOR KEY SHARE",c,tx)){check.Parameters.AddWithValue("t",tenant);check.Parameters.AddWithValue("c",companyId);check.Parameters.AddWithValue("movement",movementId);var value=await check.ExecuteScalarAsync(ct);if(value is not Guid item)return Results.NotFound();itemId=item;}
  var id=Guid.NewGuid();try{await using var q=new NpgsqlCommand("INSERT INTO inventory_movement_tracking(id,tenant_id,company_id,movement_id,item_id,lot_id,serial_id,quantity) VALUES(@id,@t,@c,@movement,@item,@lot,@serial,@quantity)",c,tx);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("movement",movementId);q.Parameters.AddWithValue("item",itemId);q.Parameters.AddWithValue("lot",(object?)input.LotId??DBNull.Value);q.Parameters.AddWithValue("serial",(object?)input.SerialId??DBNull.Value);q.Parameters.AddWithValue("quantity",input.Quantity);await q.ExecuteNonQueryAsync(ct);}catch(PostgresException e)when(e.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RaiseException or PostgresErrorCodes.CheckViolation){return Results.Conflict(new{error="ردیابی با سیاست کالا، گردش انبار یا شناسه انتخاب‌شده سازگار نیست یا قبلاً ثبت شده است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_MOVEMENT_TRACKED","INVENTORY_MOVEMENT_TRACKING",id,new{movementId,itemId,input.LotId,input.SerialId,input.Quantity},ct);await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/inventory/movements/{movementId}/tracking/{id}",new{id,movementId,itemId,input.LotId,input.SerialId,input.Quantity});
 }

 private static async Task<IResult> List(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
  var warehouses=new List<object>();await using(var cmd=new NpgsqlCommand("SELECT id,warehouse_code,warehouse_name,address,is_active FROM inventory_warehouses WHERE tenant_id=@t AND company_id=@c ORDER BY warehouse_code",c,tx))
  {cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))warehouses.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),address=r.GetString(3),isActive=r.GetBoolean(4)});}
  var items=new List<object>();await using(var cmd=new NpgsqlCommand("SELECT id,item_code,item_name,unit_code,barcode,category,is_active,tracking_mode FROM inventory_items WHERE tenant_id=@t AND company_id=@c ORDER BY item_code",c,tx))
  {cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))items.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),unit=r.GetString(3),barcode=r.GetString(4),category=r.GetString(5),isActive=r.GetBoolean(6),trackingMode=r.GetString(7)});}
  var stock=new List<object>();await using(var cmd=new NpgsqlCommand("""
   SELECT b.warehouse_id,w.warehouse_name,b.item_id,i.item_code,i.item_name,i.unit_code,
          b.quantity::text,b.average_unit_cost::text,(b.quantity*b.average_unit_cost)::text
     FROM inventory_stock_balances b
     JOIN inventory_warehouses w ON w.tenant_id=b.tenant_id AND w.company_id=b.company_id AND w.id=b.warehouse_id
     JOIN inventory_items i ON i.tenant_id=b.tenant_id AND i.company_id=b.company_id AND i.id=b.item_id
    WHERE b.tenant_id=@t AND b.company_id=@c ORDER BY w.warehouse_code,i.item_code
   """,c,tx))
  {cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))stock.Add(new{warehouseId=r.GetGuid(0),warehouseName=r.GetString(1),itemId=r.GetGuid(2),itemCode=r.GetString(3),itemName=r.GetString(4),unit=r.GetString(5),quantity=r.GetString(6),averageUnitCost=r.GetString(7),inventoryValue=r.GetString(8)});}
  await tx.CommitAsync(ct);return Results.Ok(new{warehouses,items,stock});
 }
 private static async Task<IResult> CreateWarehouse(Guid companyId,InventoryWarehouseInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var code=input.Code?.Trim();var name=input.Name?.Trim();var address=input.Address?.Trim()??"";
  if(string.IsNullOrWhiteSpace(code)||code.Length>40||string.IsNullOrWhiteSpace(name)||name.Length>160||address.Length>500)
   return Results.ValidationProblem(new Dictionary<string,string[]>{{"warehouse",["کد، نام یا نشانی انبار معتبر نیست."]}});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_MANAGE",ct))return Results.Forbid();
  var id=Guid.NewGuid();try{await using var cmd=new NpgsqlCommand("INSERT INTO inventory_warehouses(id,tenant_id,company_id,warehouse_code,warehouse_name,address,created_by) VALUES(@id,@t,@c,@code,@name,@address,@actor)",c,tx);
   cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("code",code!);cmd.Parameters.AddWithValue("name",name!);cmd.Parameters.AddWithValue("address",address);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
  }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد انبار در این شرکت تکراری است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_WAREHOUSE_CREATED","INVENTORY_WAREHOUSE",id,new{code,name},ct);await tx.CommitAsync(ct);
  return Results.Created($"/api/companies/{companyId}/inventory/warehouses/{id}",new{id,code,name,address,isActive=true});
 }
 private static async Task<IResult> CreateItem(Guid companyId,InventoryItemInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var code=input.Code?.Trim();var name=input.Name?.Trim();var unit=input.Unit?.Trim();var barcode=input.Barcode?.Trim()??"";var category=input.Category?.Trim()??"";var tracking=(input.TrackingMode??"NONE").Trim().ToUpperInvariant();
  if(string.IsNullOrWhiteSpace(code)||code.Length>60||string.IsNullOrWhiteSpace(name)||name.Length>200||string.IsNullOrWhiteSpace(unit)||unit.Length>24||barcode.Length>80||category.Length>100||tracking is not("NONE" or "LOT" or "SERIAL"))
   return Results.ValidationProblem(new Dictionary<string,string[]>{{"item",["کد، نام، واحد یا مشخصات کالا معتبر نیست."]}});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_MANAGE",ct))return Results.Forbid();
  var id=Guid.NewGuid();try{await using var cmd=new NpgsqlCommand("INSERT INTO inventory_items(id,tenant_id,company_id,item_code,item_name,unit_code,barcode,category,tracking_mode,created_by) VALUES(@id,@t,@c,@code,@name,@unit,@barcode,@category,@tracking,@actor)",c,tx);
   cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("code",code!);cmd.Parameters.AddWithValue("name",name!);cmd.Parameters.AddWithValue("unit",unit!);cmd.Parameters.AddWithValue("barcode",barcode);cmd.Parameters.AddWithValue("category",category);cmd.Parameters.AddWithValue("tracking",tracking);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
  }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد کالا یا بارکد در این شرکت تکراری است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_ITEM_CREATED","INVENTORY_ITEM",id,new{code,name,unit,tracking},ct);await tx.CommitAsync(ct);
  return Results.Created($"/api/companies/{companyId}/inventory/items/{id}",new{id,code,name,unit,barcode,category,trackingMode=tracking,isActive=true});
 }
 private static async Task<IResult> CreateDocument(Guid companyId,InventoryDocumentInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var number=input.Number?.Trim();var type=input.Type?.Trim().ToUpperInvariant();var description=input.Description?.Trim()??"";
  if(string.IsNullOrWhiteSpace(number)||number.Length>60||type is not ("RECEIPT" or "ISSUE" or "TRANSFER")||input.SourceWarehouseId==Guid.Empty||input.DocumentDate==default||input.Lines is null||input.Lines.Count is <1 or >500||description.Length>500)
   return Results.ValidationProblem(new Dictionary<string,string[]>{{"document",["سربرگ سند یا تعداد ردیف‌ها معتبر نیست."]}});
  if((type=="TRANSFER"&&(!input.DestinationWarehouseId.HasValue||input.DestinationWarehouseId==input.SourceWarehouseId))||(type!="TRANSFER"&&input.DestinationWarehouseId.HasValue))
   return Results.ValidationProblem(new Dictionary<string,string[]>{{"destinationWarehouseId",["انبار مقصد فقط برای انتقال و متفاوت از انبار مبدأ الزامی است."]}});
  var normalized=new List<InventoryDocumentLineInput>();foreach(var line in input.Lines){if(line.ItemId==Guid.Empty||!decimal.TryParse(line.Quantity,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out var q)||q<=0||q!=decimal.Round(q,6)||!decimal.TryParse(line.UnitCost??"0",System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out var cost)||cost<0||cost!=decimal.Round(cost,8)||(type!="RECEIPT"&&cost!=0))return Results.ValidationProblem(new Dictionary<string,string[]>{{"lines",["تعداد باید مثبت با حداکثر ۶ رقم اعشار باشد؛ بهای واحد فقط در رسید و با حداکثر ۸ رقم اعشار تعیین می‌شود."]}});normalized.Add(line);}
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_DOCUMENTS_CREATE",ct))return Results.Forbid();
  foreach(var wh in new[]{input.SourceWarehouseId,input.DestinationWarehouseId}.Where(x=>x.HasValue).Select(x=>x!.Value).Distinct()){
   await using var cmd=new NpgsqlCommand("SELECT 1 FROM inventory_warehouses WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active FOR KEY SHARE",c,tx);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",wh);if(await cmd.ExecuteScalarAsync(ct) is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"warehouse",["انبار فعال متعلق به این شرکت یافت نشد."]}});
  }
  foreach(var item in normalized.Select(x=>x.ItemId).Distinct()){await using var cmd=new NpgsqlCommand("SELECT 1 FROM inventory_items WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active",c,tx);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",item);if(await cmd.ExecuteScalarAsync(ct) is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"item",["یکی از کالاها فعال نیست یا به این شرکت تعلق ندارد."]}});}
  var id=Guid.NewGuid();try{await using var cmd=new NpgsqlCommand("INSERT INTO inventory_documents(id,tenant_id,company_id,document_number,document_type,document_date,source_warehouse_id,destination_warehouse_id,description,created_by) VALUES(@id,@t,@c,@number,@type,@date,@source,@destination,@description,@actor)",c,tx);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("number",number!);cmd.Parameters.AddWithValue("type",type!);cmd.Parameters.AddWithValue("date",input.DocumentDate);cmd.Parameters.AddWithValue("source",input.SourceWarehouseId);cmd.Parameters.AddWithValue("destination",(object?)input.DestinationWarehouseId??DBNull.Value);cmd.Parameters.AddWithValue("description",description);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
   for(var i=0;i<normalized.Count;i++){var line=normalized[i];await using var cmdLine=new NpgsqlCommand("INSERT INTO inventory_document_lines(tenant_id,company_id,document_id,line_number,item_id,quantity,unit_cost) VALUES(@t,@c,@doc,@line,@item,@qty,@cost)",c,tx);cmdLine.Parameters.AddWithValue("t",tenant);cmdLine.Parameters.AddWithValue("c",companyId);cmdLine.Parameters.AddWithValue("doc",id);cmdLine.Parameters.AddWithValue("line",i+1);cmdLine.Parameters.AddWithValue("item",line.ItemId);cmdLine.Parameters.AddWithValue("qty",decimal.Parse(line.Quantity,System.Globalization.CultureInfo.InvariantCulture));cmdLine.Parameters.AddWithValue("cost",decimal.Parse(line.UnitCost??"0",System.Globalization.CultureInfo.InvariantCulture));await cmdLine.ExecuteNonQueryAsync(ct);}
  }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره سند انبار در این شرکت تکراری است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_DOCUMENT_DRAFTED","INVENTORY_DOCUMENT",id,new{number,type,lines=normalized.Count},ct);await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/inventory/documents/{id}",new{id,number,type,status="DRAFT"});
 }
 private static async Task<IResult> PostDocument(Guid companyId,Guid documentId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_DOCUMENTS_POST",ct))return Results.Forbid();
  string type;Guid source;Guid? destination;string number;DateOnly date;
  await using(var cmd=new NpgsqlCommand("SELECT document_type,source_warehouse_id,destination_warehouse_id,document_number,document_date,document_status FROM inventory_documents WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){
   cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",documentId);await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();type=r.GetString(0);source=r.GetGuid(1);destination=r.IsDBNull(2)?null:r.GetGuid(2);number=r.GetString(3);date=r.GetFieldValue<DateOnly>(4);if(r.GetString(5)!="DRAFT")return Results.Conflict(new{error="فقط پیش‌نویس قابل ثبت است."});}
  var lines=new List<(Guid Id,Guid Item,decimal Qty,decimal UnitCost)>();await using(var cmd=new NpgsqlCommand("SELECT id,item_id,quantity,unit_cost FROM inventory_document_lines WHERE tenant_id=@t AND company_id=@c AND document_id=@id ORDER BY line_number",c,tx)){cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",documentId);await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))lines.Add((r.GetGuid(0),r.GetGuid(1),r.GetDecimal(2),r.GetDecimal(3)));}
  if(lines.Count==0)return Results.Conflict(new{error="سند بدون ردیف قابل ثبت نیست."});
  foreach(var line in lines){
   var sourceBalance=await LockBalance(c,tx,tenant,companyId,source,line.Item,ct);
   if(type=="ISSUE"||type=="TRANSFER"){
    decimal reserved;await using(var q=new NpgsqlCommand("SELECT coalesce(sum(reserved_quantity-consumed_quantity),0) FROM production_reservations WHERE tenant_id=@t AND company_id=@c AND warehouse_id=@w AND item_id=@item AND reservation_status='ACTIVE'",c,tx)){q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("w",source);q.Parameters.AddWithValue("item",line.Item);reserved=Convert.ToDecimal(await q.ExecuteScalarAsync(ct));}
    var available=sourceBalance.Quantity-reserved;if(available<line.Qty)return Results.Conflict(new{error=$"موجودی آزاد کالا کافی نیست؛ موجودی فیزیکی: {sourceBalance.Quantity}، رزرو تولید: {reserved}، موجودی آزاد: {available}، درخواست: {line.Qty}."});
   }
   if(type=="RECEIPT"){var next=sourceBalance.Quantity+line.Qty;var avg=next==0?0:((sourceBalance.Quantity*sourceBalance.AverageCost)+(line.Qty*line.UnitCost))/next;await UpdateBalance(c,tx,tenant,companyId,source,line.Item,next,avg,ct);await Movement(c,tx,tenant,companyId,source,line.Item,documentId,line.Id,"RECEIPT",line.Qty,line.UnitCost,actor,ct);}
   else if(type=="ISSUE"){var cost=sourceBalance.AverageCost;await UpdateBalance(c,tx,tenant,companyId,source,line.Item,sourceBalance.Quantity-line.Qty,cost,ct);await Movement(c,tx,tenant,companyId,source,line.Item,documentId,line.Id,"ISSUE",-line.Qty,cost,actor,ct);}
   else {var cost=sourceBalance.AverageCost;await UpdateBalance(c,tx,tenant,companyId,source,line.Item,sourceBalance.Quantity-line.Qty,cost,ct);await Movement(c,tx,tenant,companyId,source,line.Item,documentId,line.Id,"TRANSFER_OUT",-line.Qty,cost,actor,ct);var destBalance=await LockBalance(c,tx,tenant,companyId,destination!.Value,line.Item,ct);var destQty=destBalance.Quantity+line.Qty;var destAvg=destQty==0?0:((destBalance.Quantity*destBalance.AverageCost)+(line.Qty*cost))/destQty;await UpdateBalance(c,tx,tenant,companyId,destination.Value,line.Item,destQty,destAvg,ct);await Movement(c,tx,tenant,companyId,destination.Value,line.Item,documentId,line.Id,"TRANSFER_IN",line.Qty,cost,actor,ct);}
  }
  await using(var cmd=new NpgsqlCommand("UPDATE inventory_documents SET document_status='POSTED',posted_by=@actor,posted_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx)){cmd.Parameters.AddWithValue("actor",actor);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",documentId);await cmd.ExecuteNonQueryAsync(ct);}
  await Audit(c,tx,tenant,companyId,actor,"INVENTORY_DOCUMENT_POSTED","INVENTORY_DOCUMENT",documentId,new{number,type,date},ct);await tx.CommitAsync(ct);return Results.Ok(new{id=documentId,number,status="POSTED",accountingStatus="NOT_POSTED"});
 }
 private static async Task<(decimal Quantity,decimal AverageCost)> LockBalance(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid warehouse,Guid item,CancellationToken ct)
 {
  await using(var ins=new NpgsqlCommand("INSERT INTO inventory_stock_balances(tenant_id,company_id,warehouse_id,item_id) VALUES(@t,@c,@w,@i) ON CONFLICT DO NOTHING",c,tx)){ins.Parameters.AddWithValue("t",tenant);ins.Parameters.AddWithValue("c",company);ins.Parameters.AddWithValue("w",warehouse);ins.Parameters.AddWithValue("i",item);await ins.ExecuteNonQueryAsync(ct);}
  await using var cmd=new NpgsqlCommand("SELECT quantity,average_unit_cost FROM inventory_stock_balances WHERE tenant_id=@t AND company_id=@c AND warehouse_id=@w AND item_id=@i FOR UPDATE",c,tx);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("w",warehouse);cmd.Parameters.AddWithValue("i",item);await using var r=await cmd.ExecuteReaderAsync(ct);await r.ReadAsync(ct);return(r.GetDecimal(0),r.GetDecimal(1));
 }
 private static async Task UpdateBalance(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid company,Guid w,Guid i,decimal q,decimal cost,CancellationToken ct)
 {await using var cmd=new NpgsqlCommand("UPDATE inventory_stock_balances SET quantity=@q,average_unit_cost=@cost,updated_at=now() WHERE tenant_id=@t AND company_id=@c AND warehouse_id=@w AND item_id=@i",c,tx);cmd.Parameters.AddWithValue("q",q);cmd.Parameters.AddWithValue("cost",cost);cmd.Parameters.AddWithValue("t",t);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("w",w);cmd.Parameters.AddWithValue("i",i);await cmd.ExecuteNonQueryAsync(ct);}
 private static async Task Movement(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid company,Guid w,Guid i,Guid doc,Guid line,string type,decimal qty,decimal cost,Guid actor,CancellationToken ct)
 {await using var cmd=new NpgsqlCommand("INSERT INTO inventory_stock_movements(tenant_id,company_id,warehouse_id,item_id,document_id,document_line_id,movement_type,quantity_delta,unit_cost,extended_cost,created_by) VALUES(@t,@c,@w,@i,@doc,@line,@type,@qty,@cost,@total,@actor)",c,tx);cmd.Parameters.AddWithValue("t",t);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("w",w);cmd.Parameters.AddWithValue("i",i);cmd.Parameters.AddWithValue("doc",doc);cmd.Parameters.AddWithValue("line",line);cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("qty",qty);cmd.Parameters.AddWithValue("cost",cost);cmd.Parameters.AddWithValue("total",Math.Abs(qty)*cost);cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);}
 private static async Task<IResult> Movements(Guid companyId,Guid? itemId,Guid? warehouseId,DateOnly? fromDate,DateOnly? toDate,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();if(fromDate.HasValue&&toDate.HasValue&&toDate<fromDate)return Results.BadRequest(new{error="بازه تاریخ نامعتبر است."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVENTORY_READ",ct))return Results.Forbid();
  var rows=new List<object>();await using(var cmd=new NpgsqlCommand("""
   SELECT m.id,m.occurred_at,m.movement_type,m.quantity_delta::text,m.unit_cost::text,m.extended_cost::text,
          i.item_code,i.item_name,w.warehouse_code,w.warehouse_name,d.document_number
     FROM inventory_stock_movements m JOIN inventory_items i ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.item_id
     JOIN inventory_warehouses w ON w.tenant_id=m.tenant_id AND w.company_id=m.company_id AND w.id=m.warehouse_id
     JOIN inventory_documents d ON d.tenant_id=m.tenant_id AND d.company_id=m.company_id AND d.id=m.document_id
    WHERE m.tenant_id=@t AND m.company_id=@c AND (@item::uuid IS NULL OR m.item_id=@item)
      AND (@warehouse::uuid IS NULL OR m.warehouse_id=@warehouse)
      AND (@from::date IS NULL OR m.occurred_at::date>=@from) AND (@to::date IS NULL OR m.occurred_at::date<=@to)
    ORDER BY m.occurred_at DESC,m.id DESC LIMIT 1000
   """,c,tx)){cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("item",(object?)itemId??DBNull.Value);cmd.Parameters.AddWithValue("warehouse",(object?)warehouseId??DBNull.Value);cmd.Parameters.AddWithValue("from",(object?)fromDate??DBNull.Value);cmd.Parameters.AddWithValue("to",(object?)toDate??DBNull.Value);await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),date=r.GetDateTime(1),type=r.GetString(2),quantityDelta=r.GetString(3),unitCost=r.GetString(4),totalCost=r.GetString(5),itemCode=r.GetString(6),itemName=r.GetString(7),warehouseCode=r.GetString(8),warehouseName=r.GetString(9),documentNumber=r.GetString(10)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct)
 {await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);}
}
public sealed record InventoryWarehouseInput(string? Code,string? Name,string? Address);
public sealed record InventoryItemInput(string? Code,string? Name,string? Unit,string? Barcode,string? Category,string? TrackingMode="NONE");
public sealed record InventoryDocumentInput(string? Number,string? Type,DateOnly DocumentDate,Guid SourceWarehouseId,Guid? DestinationWarehouseId,string? Description,List<InventoryDocumentLineInput>? Lines);
public sealed record InventoryDocumentLineInput(Guid ItemId,string Quantity,string? UnitCost);

public sealed record InventoryLotInput(string? LotCode,DateOnly? ManufacturedOn,DateOnly? ExpiresOn,string? SupplierLotCode);
public sealed record InventorySerialInput(string? SerialNumber,string? ManufacturerSerial);
public sealed record InventoryUnitConversionInput(string? FromUnitCode,decimal ConversionFactor,DateOnly EffectiveFrom,DateOnly? EffectiveTo,string? SourceReference);
public sealed record InventoryMovementTrackingInput(Guid? LotId,Guid? SerialId,decimal Quantity);
