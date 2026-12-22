using System.Globalization;
using System.Security.Claims;
using Npgsql;

public static class InvoiceEndpoints
{
 public static void Map(WebApplication app)
 {
  var group=app.MapGroup("/api/companies/{companyId:guid}/invoices").RequireAuthorization();
  group.MapGet("/",List);
  group.MapPost("/",Create);
  group.MapPost("/{invoiceId:guid}/settlements",Settle);
  group.MapGet("/aging",Aging);
 }

 private static async Task<IResult> List(Guid companyId,string? type,Guid? partnerId,DateOnly? fromDate,DateOnly? toDate,
  ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var normalized=Norm(type);
  if(normalized is not null&&!new[]{"SALE","PURCHASE"}.Contains(normalized))return Results.BadRequest(new{error="نوع فاکتور نامعتبر است."});
  if(fromDate is not null&&toDate is not null&&toDate<fromDate)return Results.BadRequest(new{error="بازه تاریخ نامعتبر است."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct))return Results.Forbid();
  await using var cmd=new NpgsqlCommand("""
   SELECT i.id,i.invoice_type,i.invoice_number,i.invoice_date,i.due_date,i.currency_code,
          i.subtotal::text,i.discount_total::text,i.tax_total::text,i.grand_total::text,
          p.id,p.partner_code,p.display_name,
          coalesce(s.paid,0)::text,(i.grand_total-coalesce(s.paid,0))::text,i.description
     FROM invoice_documents i
     JOIN business_partners p ON p.tenant_id=i.tenant_id AND p.company_id=i.company_id AND p.id=i.partner_id
     LEFT JOIN LATERAL(
       SELECT coalesce(sum(x.amount),0) paid
         FROM invoice_settlements x
        WHERE x.tenant_id=i.tenant_id AND x.company_id=i.company_id AND x.invoice_id=i.id
          AND NOT EXISTS (
              SELECT 1
                FROM treasury_instrument_invoice_allocations a
                JOIN treasury_instrument_invoice_allocation_reversals r
                  ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
               WHERE a.tenant_id=x.tenant_id AND a.company_id=x.company_id AND a.settlement_id=x.id
          )
     )s ON true
    WHERE i.tenant_id=@t AND i.company_id=@c
      AND (@type::text IS NULL OR i.invoice_type=@type)
      AND (@partner::uuid IS NULL OR i.partner_id=@partner)
      AND (@from::date IS NULL OR i.invoice_date>=@from)
      AND (@to::date IS NULL OR i.invoice_date<=@to)
    ORDER BY i.invoice_date DESC,i.invoice_number DESC LIMIT 500
   """,c,tx);
  cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
  cmd.Parameters.AddWithValue("type",(object?)normalized??DBNull.Value);
  cmd.Parameters.AddWithValue("partner",(object?)partnerId??DBNull.Value);
  cmd.Parameters.AddWithValue("from",(object?)fromDate??DBNull.Value);cmd.Parameters.AddWithValue("to",(object?)toDate??DBNull.Value);
  var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))
   rows.Add(new{id=r.GetGuid(0),type=r.GetString(1),number=r.GetString(2),invoiceDate=r.GetFieldValue<DateOnly>(3),
    dueDate=r.GetFieldValue<DateOnly>(4),currencyCode=r.GetString(5).Trim(),subtotal=r.GetString(6),discountTotal=r.GetString(7),
    taxTotal=r.GetString(8),grandTotal=r.GetString(9),partnerId=r.GetGuid(10),partnerCode=r.GetString(11),partnerName=r.GetString(12),
    settledAmount=r.GetString(13),outstandingAmount=r.GetString(14),description=r.GetString(15)});
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }

 private static async Task<IResult> Create(Guid companyId,CreateInvoice input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var type=Norm(input.Type);var number=input.Number?.Trim();var currency=Norm(input.CurrencyCode);
  if(type is null||!new[]{"SALE","PURCHASE"}.Contains(type)||input.PartnerId==Guid.Empty||
   string.IsNullOrWhiteSpace(number)||number.Length>60||currency is null||currency.Length!=3||!currency.All(char.IsAsciiLetterUpper)||
   input.DueDate<input.InvoiceDate||input.Lines is null||input.Lines.Count is <1 or >100||
   (input.Description?.Length??0)>500)
   return Results.ValidationProblem(new Dictionary<string,string[]>{{"invoice",["اطلاعات سربرگ فاکتور معتبر نیست."]}});
  var lines=new List<ComputedInvoiceLine>();decimal subtotal=0,discountTotal=0,taxTotal=0,grandTotal=0;
  foreach(var line in input.Lines)
  {
   if(string.IsNullOrWhiteSpace(line.Description)||line.Description.Trim().Length>300||
    !Dec(line.Quantity,out var qty)||qty<=0||!Dec(line.UnitPrice,out var price)||price<0||
    !Dec(line.DiscountAmount??"0",out var discount)||discount<0||
    !Dec(line.TaxRate??"0",out var taxRate)||taxRate<0||taxRate>100||qty!=decimal.Round(qty,6)||price!=Round(price)||discount!=Round(discount)||taxRate!=decimal.Round(taxRate,6))
    return Results.ValidationProblem(new Dictionary<string,string[]>{{"lines",["مقادیر ردیف فاکتور معتبر نیستند."]}});
   var gross=Round(qty*price);if(discount>gross)return Results.ValidationProblem(new Dictionary<string,string[]>{{"lines",["تخفیف از مبلغ ناخالص ردیف بیشتر است."]}});
   var tax=Round((gross-discount)*taxRate/100m);var total=Round(gross-discount+tax);
   if(total<=0)return Results.ValidationProblem(new Dictionary<string,string[]>{{"lines",["مبلغ نهایی هر ردیف باید مثبت باشد."]}});
   lines.Add(new(line.Description.Trim(),qty,price,discount,taxRate,tax,total));
   subtotal+=gross;discountTotal+=discount;taxTotal+=tax;grandTotal+=total;
  }
  subtotal=Round(subtotal);discountTotal=Round(discountTotal);taxTotal=Round(taxTotal);grandTotal=Round(grandTotal);
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_MANAGE",ct))return Results.Forbid();
  await using(var pc=new NpgsqlCommand("""
   SELECT partner_type FROM business_partners WHERE tenant_id=@t AND company_id=@c AND id=@p AND is_active=true FOR KEY SHARE
   """,c,tx))
  {
   pc.Parameters.AddWithValue("t",tenant);pc.Parameters.AddWithValue("c",companyId);pc.Parameters.AddWithValue("p",input.PartnerId);
   var partnerType=await pc.ExecuteScalarAsync(ct) as string;
   if(partnerType is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"partnerId",["طرف حساب فعال در این شرکت یافت نشد."]}});
   if((type=="SALE"&&partnerType is not ("CUSTOMER" or "BOTH"))||(type=="PURCHASE"&&partnerType is not ("SUPPLIER" or "BOTH")) )
    return Results.ValidationProblem(new Dictionary<string,string[]>{{"partnerId",["نوع طرف حساب با فاکتور فروش یا خرید سازگار نیست."]}});
  }
  var id=Guid.NewGuid();
  try{
   await using(var cmd=new NpgsqlCommand("""
    INSERT INTO invoice_documents(id,tenant_id,company_id,partner_id,invoice_type,invoice_number,invoice_date,due_date,currency_code,subtotal,discount_total,tax_total,grand_total,description,created_by)
    VALUES(@id,@t,@c,@p,@type,@number,@date,@due,@currency,@subtotal,@discount,@tax,@total,@description,@actor)
   """,c,tx))
   {
    cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
    cmd.Parameters.AddWithValue("p",input.PartnerId);cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("number",number!);
    cmd.Parameters.AddWithValue("date",input.InvoiceDate);cmd.Parameters.AddWithValue("due",input.DueDate);cmd.Parameters.AddWithValue("currency",currency);
    cmd.Parameters.AddWithValue("subtotal",subtotal);cmd.Parameters.AddWithValue("discount",discountTotal);cmd.Parameters.AddWithValue("tax",taxTotal);
    cmd.Parameters.AddWithValue("total",grandTotal);cmd.Parameters.AddWithValue("description",input.Description?.Trim()??"");cmd.Parameters.AddWithValue("actor",actor);
    await cmd.ExecuteNonQueryAsync(ct);
   }
   for(var n=0;n<lines.Count;n++){
    var x=lines[n];await using var cmd=new NpgsqlCommand("""
     INSERT INTO invoice_lines(tenant_id,company_id,invoice_id,line_number,description,quantity,unit_price,discount_amount,tax_rate,tax_amount,line_total)
     VALUES(@t,@c,@id,@line,@description,@quantity,@price,@discount,@rate,@tax,@total)
    """,c,tx);
    cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",id);
    cmd.Parameters.AddWithValue("line",n+1);cmd.Parameters.AddWithValue("description",x.Description);cmd.Parameters.AddWithValue("quantity",x.Quantity);
    cmd.Parameters.AddWithValue("price",x.UnitPrice);cmd.Parameters.AddWithValue("discount",x.Discount);cmd.Parameters.AddWithValue("rate",x.TaxRate);
    cmd.Parameters.AddWithValue("tax",x.Tax);cmd.Parameters.AddWithValue("total",x.Total);await cmd.ExecuteNonQueryAsync(ct);
   }
  }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره فاکتور از قبل در همین شرکت و نوع ثبت شده است."});}
  await Audit(c,tx,tenant,companyId,actor,"INVOICE_ISSUED","INVOICE",id,new{type,number,partnerId=input.PartnerId,grandTotal=grandTotal.ToString(CultureInfo.InvariantCulture),currency},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/invoices/{id}",new{id,type,number,grandTotal=grandTotal.ToString(CultureInfo.InvariantCulture),currencyCode=currency});
 }

 private static async Task<IResult> Settle(Guid companyId,Guid invoiceId,CreateInvoiceSettlement input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  if(!Dec(input.Amount,out var amount)||amount<=0||(input.Reference?.Length??0)>120||(input.Description?.Length??0)>300)
   return Results.ValidationProblem(new Dictionary<string,string[]>{{"settlement",["مبلغ و مشخصات تسویه معتبر نیست."]}});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICE_SETTLEMENTS_MANAGE",ct))return Results.Forbid();
  await using(var cmd=new NpgsqlCommand("""
   INSERT INTO invoice_settlements(tenant_id,company_id,invoice_id,settlement_date,amount,reference,description,created_by)
   VALUES(@t,@c,@invoice,@date,@amount,@reference,@description,@actor) RETURNING id
  """,c,tx))
  {
   cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("invoice",invoiceId);
   cmd.Parameters.AddWithValue("date",input.SettlementDate);cmd.Parameters.AddWithValue("amount",amount);
   cmd.Parameters.AddWithValue("reference",input.Reference?.Trim()??"");cmd.Parameters.AddWithValue("description",input.Description?.Trim()??"");
   cmd.Parameters.AddWithValue("actor",actor);
   try{
    var id=(Guid)(await cmd.ExecuteScalarAsync(ct)??throw new InvalidOperationException("Settlement insert returned no id."));
    await Audit(c,tx,tenant,companyId,actor,"INVOICE_SETTLEMENT_RECORDED","INVOICE_SETTLEMENT",id,new{invoiceId,amount=amount.ToString(CultureInfo.InvariantCulture),input.SettlementDate},ct);
    await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/invoices/{invoiceId}/settlements/{id}",new{id,invoiceId,amount=amount.ToString(CultureInfo.InvariantCulture)});
   }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.RaiseException||ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.Conflict(new{error="مبلغ تسویه از مانده فاکتور بیشتر است یا فاکتور یافت نشد."});}
  }
 }

 private static async Task<IResult> Aging(Guid companyId,DateOnly? asOf,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
  var date=asOf??DateOnly.FromDateTime(DateTime.UtcNow);
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,tenant,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"INVOICES_READ",ct))return Results.Forbid();
  await using var cmd=new NpgsqlCommand("""
   WITH balances AS(
    SELECT i.invoice_type,i.currency_code,i.due_date,i.grand_total-coalesce(sum(s.amount),0) outstanding
      FROM invoice_documents i LEFT JOIN invoice_settlements s
       ON s.tenant_id=i.tenant_id AND s.company_id=i.company_id AND s.invoice_id=i.id
      AND NOT EXISTS (
          SELECT 1
            FROM treasury_instrument_invoice_allocations a
            JOIN treasury_instrument_invoice_allocation_reversals r
              ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
           WHERE a.tenant_id=s.tenant_id AND a.company_id=s.company_id AND a.settlement_id=s.id
      )
     WHERE i.tenant_id=@t AND i.company_id=@c AND i.invoice_date<=@asof
     GROUP BY i.id,i.invoice_type,i.currency_code,i.due_date,i.grand_total
   )
   SELECT invoice_type,currency_code,
    CASE WHEN due_date>=@asof THEN 'NOT_DUE'
         WHEN @asof-due_date BETWEEN 1 AND 30 THEN 'DAYS_01_30'
         WHEN @asof-due_date BETWEEN 31 AND 60 THEN 'DAYS_31_60'
         WHEN @asof-due_date BETWEEN 61 AND 90 THEN 'DAYS_61_90'
         ELSE 'DAYS_90_PLUS' END bucket,
    count(*)::int,count(*) FILTER(WHERE due_date<@asof)::int,sum(outstanding)::text
   FROM balances WHERE outstanding>0
   GROUP BY invoice_type,currency_code,bucket ORDER BY currency_code,invoice_type,bucket
  """,c,tx);
  cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("asof",date);
  var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))
   rows.Add(new{type=r.GetString(0),currencyCode=r.GetString(1).Trim(),bucket=r.GetString(2),count=r.GetInt32(3),overdueCount=r.GetInt32(4),outstandingAmount=r.GetString(5)});
  await tx.CommitAsync(ct);return Results.Ok(new{asOf=date,groups=rows});
 }

 private static decimal Round(decimal x)=>decimal.Round(x,8,MidpointRounding.AwayFromZero);
 private static bool Dec(string? s,out decimal value)=>decimal.TryParse(s,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value);
 private static string? Norm(string? s)=>string.IsNullOrWhiteSpace(s)?null:s.Trim().ToUpperInvariant();
 private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct){
  await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);
  cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);
  cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
 }
 private sealed record ComputedInvoiceLine(string Description,decimal Quantity,decimal UnitPrice,decimal Discount,decimal TaxRate,decimal Tax,decimal Total);
}
public sealed record CreateInvoice(string? Type,Guid PartnerId,string? Number,DateOnly InvoiceDate,DateOnly DueDate,string? CurrencyCode,string? Description,List<CreateInvoiceLine>? Lines);
public sealed record CreateInvoiceLine(string? Description,string? Quantity,string? UnitPrice,string? DiscountAmount,string? TaxRate);
public sealed record CreateInvoiceSettlement(DateOnly SettlementDate,string? Amount,string? Reference,string? Description);
