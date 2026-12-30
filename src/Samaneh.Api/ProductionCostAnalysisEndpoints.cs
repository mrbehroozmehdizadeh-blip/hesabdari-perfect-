using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using Npgsql;

public static class ProductionCostAnalysisEndpoints
{
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/production/orders/{orderId:guid}/cost-analysis").RequireAuthorization();
  g.MapGet("/",Get);g.MapGet("/export.csv",ExportCsv);g.MapPost("/snapshots",CreateSnapshot);
 }
 private sealed record ConsumptionUnitTrace(decimal EnteredQuantity,string EnteredUnitCode,decimal ConversionFactor,decimal BaseQuantity,Guid? ConversionId,string FunctionalCurrencyCode,decimal ExtendedCost);
 private sealed record MaterialLine(Guid MaterialLineId,string ItemCode,string ItemName,string StockUnitCode,decimal PlannedQuantity,decimal ActualQuantity,decimal QuantityVariance,decimal PlannedUnitCost,decimal ActualUnitCost,decimal PlannedCost,decimal ActualCost,decimal PriceVariance,decimal QuantityVarianceCost,decimal TotalCostVariance,List<ConsumptionUnitTrace> ConsumptionTraces);
 private sealed record ActualCostTrace(string CostClass,string TransactionNumber,DateOnly TransactionDate,string SourceCurrencyCode,decimal SourceAmount,decimal AppliedExchangeRate,Guid? FxRateQuoteId,string FunctionalCurrencyCode,decimal FunctionalAmount,string? JournalStatus);
 private sealed record Report(Guid ProductionOrderId,string OrderNumber,string ExecutionStatus,string FunctionalCurrencyCode,decimal PlannedMaterialCost,decimal ActualMaterialCost,decimal MaterialCostVariance,decimal? MaterialCostVariancePercent,decimal LaborCost,decimal OverheadCost,decimal TotalActualManufacturingCost,decimal PlannedOutputQuantity,decimal GoodOutputQuantity,decimal ScrapQuantity,decimal YieldRate,decimal OutputQuantityVariance,decimal? ActualUnitCost,Guid? WipBatchId,string? WipStatus,bool WipApplied,List<MaterialLine> Materials,List<ActualCostTrace> ActualCostSources);
 private static bool Identity(ClaimsPrincipal p,out Guid t,out Guid a){t=Guid.Empty;a=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out t)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out a);}
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,CancellationToken ct){await using var q=new NpgsqlCommand("SELECT set_config('app.tenant_id',@t,true)",c,tx);q.Parameters.AddWithValue("t",t.ToString());await q.ExecuteNonQueryAsync(ct);}
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid a,Guid id,object p,CancellationToken ct){await using var q=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,'PRODUCTION_COST_VARIANCE_SNAPSHOT_CREATED','PRODUCTION_COST_VARIANCE_SNAPSHOT',@id,@p::jsonb)",c,tx);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("a",a);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("p",JsonSerializer.Serialize(p));await q.ExecuteNonQueryAsync(ct);}
 private static async Task<Report?> Build(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid order,CancellationToken ct)
 {
  string orderNo,runStatus,functionalCurrency;decimal plannedQty,plannedMaterial,good=0,scrap=0;Guid? wipId=null;string? wipStatus=null;
  await using(var q=new NpgsqlCommand("""
   SELECT o.order_number,r.id,r.execution_status,o.planned_quantity,o.planned_material_cost,
          fr.good_quantity,fr.scrap_quantity,w.id,w.batch_status,w.functional_currency_code,co.functional_currency
    FROM production_orders o JOIN production_execution_runs r
     ON r.tenant_id=o.tenant_id AND r.company_id=o.company_id AND r.production_order_id=o.id
    JOIN companies co ON co.tenant_id=o.tenant_id AND co.id=o.company_id
    LEFT JOIN production_finished_goods_receipts fr
     ON fr.tenant_id=o.tenant_id AND fr.company_id=o.company_id AND fr.production_order_id=o.id
    LEFT JOIN production_wip_batches w
     ON w.tenant_id=o.tenant_id AND w.company_id=o.company_id AND w.production_order_id=o.id
   WHERE o.tenant_id=@t AND o.company_id=@c AND o.id=@o
   """,c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("o",order);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return null;orderNo=r.GetString(0);runStatus=r.GetString(2);plannedQty=r.GetDecimal(3);plannedMaterial=r.GetDecimal(4);if(!r.IsDBNull(5))good=r.GetDecimal(5);if(!r.IsDBNull(6))scrap=r.GetDecimal(6);if(!r.IsDBNull(7))wipId=r.GetGuid(7);if(!r.IsDBNull(8))wipStatus=r.GetString(8);functionalCurrency=!r.IsDBNull(9)?r.GetString(9):r.GetString(10);}
  var lines=new List<MaterialLine>();decimal actualMaterial=0;await using(var q=new NpgsqlCommand("""
   SELECT m.id,i.item_code,i.item_name,m.planned_quantity,m.average_unit_cost,m.estimated_cost,
          coalesce(sum(x.quantity),0),coalesce(sum(x.extended_cost),0),i.unit_code
    FROM production_order_materials m JOIN inventory_items i
     ON i.tenant_id=m.tenant_id AND i.company_id=m.company_id AND i.id=m.material_item_id
    LEFT JOIN production_material_consumption_lines x
     ON x.tenant_id=m.tenant_id AND x.company_id=m.company_id AND x.production_order_id=m.production_order_id AND x.production_order_material_id=m.id
   WHERE m.tenant_id=@t AND m.company_id=@c AND m.production_order_id=@o
   GROUP BY m.id,i.item_code,i.item_name,i.unit_code,m.line_number
   ORDER BY m.line_number
   """,c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("o",order);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct)){var planned=r.GetDecimal(3);var plannedUnit=r.GetDecimal(4);var plannedCost=r.GetDecimal(5);var actualQty=r.GetDecimal(6);var actualCost=r.GetDecimal(7);var actualUnit=actualQty>0?actualCost/actualQty:0;var price=actualQty*(actualUnit-plannedUnit);var qtyVariance=(actualQty-planned)*plannedUnit;lines.Add(new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(8),planned,actualQty,actualQty-planned,plannedUnit,actualUnit,plannedCost,actualCost,price,qtyVariance,actualCost-plannedCost,[]));actualMaterial+=actualCost;}}
  var traces=new Dictionary<Guid,List<ConsumptionUnitTrace>>();
  await using(var q=new NpgsqlCommand("SELECT production_order_material_id,entered_quantity,entered_unit_code,conversion_factor,quantity,unit_conversion_id,functional_currency_code,extended_cost FROM production_material_consumption_lines WHERE tenant_id=@t AND company_id=@c AND production_order_id=@o ORDER BY id",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("o",order);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct)){var materialId=r.GetGuid(0);if(!traces.TryGetValue(materialId,out var list)){list=[];traces[materialId]=list;}list.Add(new(r.GetDecimal(1),r.GetString(2),r.GetDecimal(3),r.GetDecimal(4),r.IsDBNull(5)?(Guid?)null:r.GetGuid(5),r.GetString(6),r.GetDecimal(7)));}}
  for(var i=0;i<lines.Count;i++)lines[i]=lines[i] with { ConsumptionTraces=traces.TryGetValue(lines[i].MaterialLineId,out var list)?list:[] };
  decimal labor=0,overhead=0;var costSources=new List<ActualCostTrace>();
  await using(var q=new NpgsqlCommand("SELECT x.cost_class,ct.transaction_number,ct.transaction_date,ct.source_currency_code,ct.source_amount,ct.applied_exchange_rate,ct.fx_rate_quote_id,ct.functional_currency_code,ct.amount,j.entry_status FROM production_order_actual_costs x JOIN cost_transactions ct ON ct.tenant_id=x.tenant_id AND ct.company_id=x.company_id AND ct.id=x.cost_transaction_id LEFT JOIN journal_entries j ON j.tenant_id=x.tenant_id AND j.company_id=x.company_id AND j.source_cost_transaction_id=ct.id WHERE x.tenant_id=@t AND x.company_id=@c AND x.production_order_id=@o ORDER BY ct.transaction_date,ct.transaction_number",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("o",order);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct)){var costClass=r.GetString(0);var amount=r.GetDecimal(8);if(costClass=="LABOR")labor+=amount;else if(costClass=="OVERHEAD")overhead+=amount;costSources.Add(new(costClass,r.GetString(1),r.GetFieldValue<DateOnly>(2),r.GetString(3),r.GetDecimal(4),r.GetDecimal(5),r.IsDBNull(6)?(Guid?)null:r.GetGuid(6),r.GetString(7),amount,r.IsDBNull(9)?null:r.GetString(9)));}}
  var total=actualMaterial+labor+overhead;var output=good+scrap;var yield=output>0?good/output:0;decimal? unit=good>0?total/good:null;decimal? variancePercent=plannedMaterial>0?(actualMaterial-plannedMaterial)/plannedMaterial*100:null;
  return new(order,orderNo,runStatus,functionalCurrency,plannedMaterial,actualMaterial,actualMaterial-plannedMaterial,variancePercent,labor,overhead,total,plannedQty,good,scrap,yield,good-plannedQty,unit,wipId,wipStatus,wipStatus=="APPLIED",lines,costSources);
 }
 private static async Task<IResult> Get(Guid companyId,Guid orderId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_WIP_READ",ct))return Results.Forbid();
  var report=await Build(c,tx,t,companyId,orderId,ct);if(report is null)return Results.NotFound();await tx.CommitAsync(ct);return Results.Ok(report);
 }
 private static async Task<IResult> ExportCsv(Guid companyId,Guid orderId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);
  await using var tx=await c.BeginTransactionAsync(ct);
  await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_WIP_READ",ct))return Results.Forbid();
  var report=await Build(c,tx,t,companyId,orderId,ct);
  if(report is null)return Results.NotFound();
  var headers=new[]{"record_type","production_order_id","order_number","execution_status","functional_currency_code","material_code","material_name","stock_unit_code","entered_quantity","entered_unit_code","conversion_factor","base_quantity","conversion_id","planned_quantity","actual_quantity","quantity_variance","planned_unit_cost","actual_unit_cost","planned_cost","actual_cost","price_variance","quantity_variance_cost","total_cost_variance","cost_class","transaction_number","transaction_date","source_currency_code","source_amount","applied_exchange_rate","fx_rate_quote_id","functional_amount","journal_status","planned_output_quantity","good_output_quantity","scrap_quantity","yield_rate","total_actual_manufacturing_cost","actual_unit_cost_per_good_unit","wip_batch_id","wip_status","planned_material_cost","actual_material_cost","material_cost_variance","material_cost_variance_percent","labor_cost","overhead_cost"};
  var output=new StringBuilder();
  output.AppendLine(string.Join(",",headers));
  string N(decimal value)=>value.ToString(CultureInfo.InvariantCulture);
  string S(string? value)=>CsvEscape(value??"",true);
  string V(decimal value)=>CsvEscape(N(value),false);
  string G(Guid? value)=>value?.ToString("D")??"";
  string[] Base(string type)=>new[]{type,G(report.ProductionOrderId),S(report.OrderNumber),S(report.ExecutionStatus),S(report.FunctionalCurrencyCode)};
  var summary=Base("SUMMARY");
  output.AppendLine(string.Join(",",summary.Concat(new string[27]).Concat(new[]{V(report.PlannedOutputQuantity),V(report.GoodOutputQuantity),V(report.ScrapQuantity),V(report.YieldRate),V(report.TotalActualManufacturingCost),report.ActualUnitCost is decimal unit?V(unit):"",G(report.WipBatchId),S(report.WipStatus),V(report.PlannedMaterialCost),V(report.ActualMaterialCost),V(report.MaterialCostVariance),report.MaterialCostVariancePercent is decimal variancePercent?V(variancePercent):"",V(report.LaborCost),V(report.OverheadCost)})));
  foreach(var material in report.Materials)
  {
   var row=Base("MATERIAL").Concat(new[]{S(material.ItemCode),S(material.ItemName),S(material.StockUnitCode)})
    .Concat(new string[5])
    .Concat(new[]{V(material.PlannedQuantity),V(material.ActualQuantity),V(material.QuantityVariance),V(material.PlannedUnitCost),V(material.ActualUnitCost),V(material.PlannedCost),V(material.ActualCost),V(material.PriceVariance),V(material.QuantityVarianceCost),V(material.TotalCostVariance)})
    .Concat(new string[23]).ToArray();
   output.AppendLine(string.Join(",",row));
   foreach(var trace in material.ConsumptionTraces)
   {
    var rowTrace=Base("CONSUMPTION").Concat(new[]{S(material.ItemCode),S(material.ItemName),S(material.StockUnitCode),V(trace.EnteredQuantity),S(trace.EnteredUnitCode),V(trace.ConversionFactor),V(trace.BaseQuantity),G(trace.ConversionId)})
     .Concat(new string[33]).ToArray();
    output.AppendLine(string.Join(",",rowTrace));
   }
  }
  foreach(var source in report.ActualCostSources)
  {
   var row=Base("ACTUAL_COST").Concat(new string[18]).Concat(new[]{S(source.CostClass),S(source.TransactionNumber),S(source.TransactionDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)),S(source.SourceCurrencyCode),V(source.SourceAmount),V(source.AppliedExchangeRate),G(source.FxRateQuoteId),S(source.FunctionalCurrencyCode),V(source.FunctionalAmount),S(source.JournalStatus)})
    .Concat(new string[14]).ToArray();
   output.AppendLine(string.Join(",",row));
  }
  await using(var audit=new NpgsqlCommand("""
   INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload)
   VALUES(@t,@c,@a,'PRODUCTION_COST_REPORT_EXPORTED','PRODUCTION_ORDER',@o,@p::jsonb)
   """,c,tx))
  {
   audit.Parameters.AddWithValue("t",t);audit.Parameters.AddWithValue("c",companyId);audit.Parameters.AddWithValue("a",a);audit.Parameters.AddWithValue("o",orderId);
   audit.Parameters.AddWithValue("p",JsonSerializer.Serialize(new{format="CSV",functionalCurrency=report.FunctionalCurrencyCode,materialLines=report.Materials.Count,costSources=report.ActualCostSources.Count}));
   await audit.ExecuteNonQueryAsync(ct);
  }
  await tx.CommitAsync(ct);
  return Results.File(new UTF8Encoding(true).GetBytes(output.ToString()),"text/csv; charset=utf-8",$"production-cost-{orderId:N}.csv");
 }
 private static string CsvEscape(string value,bool untrustedText)
 {
  if(untrustedText&&value.Length>0&&(value[0] is '=' or '+' or '-' or '@' or '\t' or '\r'))value="'"+value;
  return "\""+value.Replace("\"","\"\"")+"\"";
 }
 private static async Task<IResult> CreateSnapshot(Guid companyId,Guid orderId,ProductionCostVarianceSnapshotInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();if(input.IdempotencyKey==Guid.Empty)return Results.BadRequest(new{error="کلید یکتای ثبت گزارش الزامی است."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PRODUCTION_WIP_MANAGE",ct))return Results.Forbid();
  var report=await Build(c,tx,t,companyId,orderId,ct);if(report is null)return Results.NotFound();if(report.WipBatchId is null||!report.WipApplied||report.GoodOutputQuantity<=0)return Results.Conflict(new{error="ثبت عکس نهایی انحراف فقط پس از تکمیل تولید و اعمال WIP مجاز است."});
  var payload=JsonSerializer.Serialize(report);var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
  await using(var lk=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@k,0))",c,tx)){lk.Parameters.AddWithValue("k",t.ToString("N")+companyId.ToString("N")+input.IdempotencyKey.ToString("N"));await lk.ExecuteNonQueryAsync(ct);}
  await using(var q=new NpgsqlCommand("SELECT id,production_order_id,request_fingerprint FROM production_cost_variance_snapshots WHERE tenant_id=@t AND company_id=@c AND idempotency_key=@key",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("key",input.IdempotencyKey);await using var r=await q.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct)){var id=r.GetGuid(0);var existingOrder=r.GetGuid(1);var oldFp=r.GetString(2);await r.CloseAsync();if(existingOrder!=orderId||oldFp!=fingerprint)return Results.Conflict(new{error="کلید یکتا قبلاً برای گزارش دیگری استفاده شده است."});await tx.CommitAsync(ct);return Results.Ok(new{id,idempotentReplay=true});}}
  await using(var q=new NpgsqlCommand("SELECT id FROM production_cost_variance_snapshots WHERE tenant_id=@t AND company_id=@c AND wip_batch_id=@w",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("w",report.WipBatchId.Value);var existing=await q.ExecuteScalarAsync(ct);if(existing is Guid prior)return Results.Conflict(new{error="برای این بسته WIP قبلاً گزارش نهایی انحراف ثبت شده است.",snapshotId=prior});}
  var idNew=Guid.NewGuid();await using(var q=new NpgsqlCommand("INSERT INTO production_cost_variance_snapshots(id,tenant_id,company_id,production_order_id,execution_run_id,wip_batch_id,planned_material_cost,actual_material_cost,material_cost_variance,labor_cost,overhead_cost,total_actual_manufacturing_cost,planned_output_quantity,good_output_quantity,scrap_quantity,yield_rate,output_quantity_variance,actual_unit_cost,snapshot_payload,idempotency_key,request_fingerprint,created_by) SELECT @id,@t,@c,@o,r.id,@w,@planned,@actual,@variance,@labor,@overhead,@total,@plannedOutput,@good,@scrap,@yield,@outputVariance,@unit,@payload::jsonb,@key,@fp,@a FROM production_execution_runs r WHERE r.tenant_id=@t AND r.company_id=@c AND r.production_order_id=@o",c,tx))
  {q.Parameters.AddWithValue("id",idNew);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("o",orderId);q.Parameters.AddWithValue("w",report.WipBatchId.Value);q.Parameters.AddWithValue("planned",report.PlannedMaterialCost);q.Parameters.AddWithValue("actual",report.ActualMaterialCost);q.Parameters.AddWithValue("variance",report.MaterialCostVariance);q.Parameters.AddWithValue("labor",report.LaborCost);q.Parameters.AddWithValue("overhead",report.OverheadCost);q.Parameters.AddWithValue("total",report.TotalActualManufacturingCost);q.Parameters.AddWithValue("plannedOutput",report.PlannedOutputQuantity);q.Parameters.AddWithValue("good",report.GoodOutputQuantity);q.Parameters.AddWithValue("scrap",report.ScrapQuantity);q.Parameters.AddWithValue("yield",report.YieldRate);q.Parameters.AddWithValue("outputVariance",report.OutputQuantityVariance);q.Parameters.AddWithValue("unit",report.ActualUnitCost??0);q.Parameters.AddWithValue("payload",payload);q.Parameters.AddWithValue("key",input.IdempotencyKey);q.Parameters.AddWithValue("fp",fingerprint);q.Parameters.AddWithValue("a",a);await q.ExecuteNonQueryAsync(ct);}
  await Audit(c,tx,t,companyId,a,idNew,new{orderId,wipBatchId=report.WipBatchId,materialVariance=report.MaterialCostVariance,totalActualCost=report.TotalActualManufacturingCost},ct);await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/production/orders/{orderId}/cost-analysis/snapshots/{idNew}",new{id=idNew,report,idempotentReplay=false});
 }
}
public sealed record ProductionCostVarianceSnapshotInput(Guid IdempotencyKey);
