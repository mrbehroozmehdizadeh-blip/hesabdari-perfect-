using System.Security.Claims;
using Npgsql;

public static class CashFlowForecastEndpoints
{
 public static void Map(WebApplication app)
 {
  app.MapGet("/api/companies/{companyId:guid}/cash-flow-forecast", async Task<IResult>
   (Guid companyId,DateOnly? asOf,int? horizonDays,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Guid.TryParse(user.FindFirst("tenant_id")?.Value,out var tenant)||
      !Guid.TryParse(user.FindFirst("sub")?.Value??user.FindFirst(ClaimTypes.NameIdentifier)?.Value,out var actor)||ds is null)
    return Results.Unauthorized();
   var start=asOf??DateOnly.FromDateTime(DateTime.UtcNow);var days=horizonDays??90;
   if(days is <1 or >365)return Results.BadRequest(new{error="افق پیش‌بینی باید بین ۱ تا ۳۶۵ روز باشد."});
   var end=start.AddDays(days);
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
   await using(var tenantCmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx)){
    tenantCmd.Parameters.AddWithValue("tenant",tenant.ToString());await tenantCmd.ExecuteNonQueryAsync(ct);
   }
   foreach(var permission in new[]{"BANK_READ","INVOICES_READ","TREASURY_READ"})
    if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,permission,ct))return Results.Forbid();

   var bank=new List<object>();
   await using(var cmd=new NpgsqlCommand("""
    WITH latest AS(
     SELECT DISTINCT ON(s.bank_account_id)s.bank_account_id,s.statement_date,s.statement_reference,s.closing_balance
      FROM bank_statements s WHERE s.tenant_id=@t AND s.company_id=@c AND s.statement_date<=@asof
      ORDER BY s.bank_account_id,s.statement_date DESC,s.imported_at DESC,s.id DESC)
    SELECT b.id,b.bank_name,b.account_title,b.currency_code,l.statement_date,l.statement_reference,l.closing_balance::text
     FROM bank_accounts b LEFT JOIN latest l ON l.bank_account_id=b.id
     WHERE b.tenant_id=@t AND b.company_id=@c AND b.is_active=true
     ORDER BY b.currency_code,b.bank_name,b.account_title
    """,c,tx)){
    cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("asof",start);
    await using var r=await cmd.ExecuteReaderAsync(ct);
    while(await r.ReadAsync(ct))bank.Add(new{bankAccountId=r.GetGuid(0),bankName=r.GetString(1),accountTitle=r.GetString(2),
     currencyCode=r.GetString(3).Trim(),statementDate=r.IsDBNull(4)?(DateOnly?)null:r.GetFieldValue<DateOnly>(4),
     statementReference=r.IsDBNull(5)?null:r.GetString(5),closingBalance=r.IsDBNull(6)?null:r.GetString(6)});
   }
   var invoices=new List<object>();
   await using(var cmd=new NpgsqlCommand("""
    WITH outstanding AS(
     SELECT i.id,i.invoice_type,i.due_date,i.currency_code,i.grand_total-coalesce(sum(s.amount),0) balance
      FROM invoice_documents i LEFT JOIN invoice_settlements s
       ON s.tenant_id=i.tenant_id AND s.company_id=i.company_id AND s.invoice_id=i.id
      WHERE i.tenant_id=@t AND i.company_id=@c
      GROUP BY i.id HAVING i.grand_total-coalesce(sum(s.amount),0)>0)
    SELECT invoice_type,currency_code,
     CASE WHEN ti.due_date<@asof THEN 'OVERDUE' WHEN ti.due_date<=@asof+7 THEN 'DUE_1_7'
      WHEN ti.due_date<=@asof+30 THEN 'DUE_8_30' WHEN ti.due_date<=@asof+90 THEN 'DUE_31_90' ELSE 'DUE_91_PLUS' END,
     count(*)::int,btrim(sum(balance)::numeric(28,8)::text)
     FROM outstanding WHERE due_date<=@until GROUP BY invoice_type,currency_code,3 ORDER BY currency_code,invoice_type,3
    """,c,tx)){
    cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("asof",start);cmd.Parameters.AddWithValue("until",end);
    await using var r=await cmd.ExecuteReaderAsync(ct);
    while(await r.ReadAsync(ct))invoices.Add(new{type=r.GetString(0),currencyCode=r.GetString(1).Trim(),bucket=r.GetString(2),count=r.GetInt32(3),amount=r.GetString(4)});
   }
   var instruments=new List<object>();
   await using(var cmd=new NpgsqlCommand("""
    SELECT ti.instrument_type,ti.currency_code,
     CASE WHEN due_date<@asof THEN 'OVERDUE' WHEN due_date<=@asof+7 THEN 'DUE_1_7'
      WHEN due_date<=@asof+30 THEN 'DUE_8_30' WHEN due_date<=@asof+90 THEN 'DUE_31_90' ELSE 'DUE_91_PLUS' END,
     instrument_status,count(*)::int,btrim(sum(ti.amount-alloc.allocated)::numeric(28,8)::text)
     FROM treasury_instruments ti
     LEFT JOIN LATERAL(SELECT coalesce(sum(a.amount),0) allocated FROM treasury_instrument_invoice_allocations a
       WHERE a.tenant_id=ti.tenant_id AND a.company_id=ti.company_id AND a.instrument_id=ti.id) alloc ON true
     WHERE ti.tenant_id=@t AND ti.company_id=@c AND ti.due_date<=@until
      AND ((ti.instrument_type='RECEIVED' AND ti.instrument_status IN('RECEIVED','DEPOSITED'))
       OR (ti.instrument_type='PAYABLE' AND ti.instrument_status='ISSUED'))
      AND ti.amount>alloc.allocated
     GROUP BY ti.instrument_type,ti.currency_code,3,ti.instrument_status
     ORDER BY ti.currency_code,ti.instrument_type,3,ti.instrument_status
    """,c,tx)){
    cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("asof",start);cmd.Parameters.AddWithValue("until",end);
    await using var r=await cmd.ExecuteReaderAsync(ct);
    while(await r.ReadAsync(ct))instruments.Add(new{type=r.GetString(0),currencyCode=r.GetString(1).Trim(),bucket=r.GetString(2),status=r.GetString(3),count=r.GetInt32(4),amount=r.GetString(5)});
   }
   await tx.CommitAsync(ct);
   return Results.Ok(new{asOf=start,until=end,horizonDays=days,actualBankBalances=bank,invoiceExposure=invoices,
    treasuryInstrumentExposure=instruments,
    interpretation="مانده بانکی بر اساس آخرین صورت‌حساب واردشده است. مواجهه فاکتورها و چک‌ها جداگانه نمایش داده می‌شوند و نباید با هم جمع شوند؛ یک چک ممکن است تسویه همان فاکتور باشد. پیش‌بینی خالص جریان نقدی محاسبه نمی‌شود."});
  }).RequireAuthorization();
 }
}
