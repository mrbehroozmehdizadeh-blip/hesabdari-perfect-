using System.Security.Claims;
using System.Text.Json;
using Npgsql;

public static class PayrollPaymentEndpoints
{
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/payroll").RequireAuthorization();
  g.MapGet("/payment-batches",List);
  g.MapGet("/payment-batches/{batchId:guid}",Get);
  g.MapPost("/runs/{runId:guid}/payment-batch",Create);
  g.MapPost("/payment-batches/{batchId:guid}/approve",Approve);
  g.MapPost("/payment-batches/{batchId:guid}/lines/{lineId:guid}/settle",Settle);
 }
 private static bool Identity(ClaimsPrincipal p,out Guid t,out Guid a){t=Guid.Empty;a=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out t)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out a);}
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,CancellationToken ct){await using var q=new NpgsqlCommand("SELECT set_config('app.tenant_id',@t,true)",c,tx);q.Parameters.AddWithValue("t",t.ToString());await q.ExecuteNonQueryAsync(ct);}
 private static async Task<bool> Perm(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid a,string p,CancellationToken ct)=>await AuthorizationQueries.HasPermission(c,tx,t,co,a,p,ct);
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid a,string type,string entity,Guid id,string payload,CancellationToken ct){await using var q=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("a",a);q.Parameters.AddWithValue("type",type);q.Parameters.AddWithValue("entity",entity);q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("payload",payload);await q.ExecuteNonQueryAsync(ct);}
 private static async Task<IResult> List(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct){
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);if(!await Perm(c,tx,t,companyId,a,"PAYROLL_PAYMENT_READ",ct)||!await Perm(c,tx,t,companyId,a,"PAYROLL_BANK_ACCOUNT_READ",ct))return Results.Forbid();
  var rows=new List<object>();await using(var q=new NpgsqlCommand("""
   SELECT b.id,b.batch_number,b.payroll_run_id,r.run_number,b.bank_account_id,k.bank_name,k.account_title,b.currency_code,
          b.total_amount::text,b.line_count,b.batch_status,b.created_at,count(l.id) FILTER(WHERE l.line_status='SETTLED')::int
   FROM payroll_payment_batches b JOIN payroll_runs r ON r.tenant_id=b.tenant_id AND r.company_id=b.company_id AND r.id=b.payroll_run_id
   JOIN bank_accounts k ON k.tenant_id=b.tenant_id AND k.company_id=b.company_id AND k.id=b.bank_account_id
   LEFT JOIN payroll_payment_batch_lines l ON l.tenant_id=b.tenant_id AND l.company_id=b.company_id AND l.batch_id=b.id
   WHERE b.tenant_id=@t AND b.company_id=@c GROUP BY b.id,r.run_number,k.bank_name,k.account_title ORDER BY b.created_at DESC
  """,c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),number=r.GetString(1),payrollRunId=r.GetGuid(2),payrollRunNumber=r.GetString(3),bankAccountId=r.GetGuid(4),bankName=r.GetString(5),bankAccountTitle=r.GetString(6),currency=r.GetString(7),amount=r.GetString(8),lineCount=r.GetInt32(9),status=r.GetString(10),createdAt=r.GetDateTime(11),settledLineCount=r.GetInt32(12)});}
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> Get(Guid companyId,Guid batchId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct){
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);if(!await Perm(c,tx,t,companyId,a,"PAYROLL_PAYMENT_READ",ct))return Results.Forbid();
  object? head=null;await using(var q=new NpgsqlCommand("""
   SELECT b.batch_number,b.payroll_run_id,r.run_number,b.bank_account_id,k.bank_name,k.account_title,b.currency_code,b.total_amount::text,b.line_count,b.batch_status,b.created_by,b.approved_by,b.approved_at
   FROM payroll_payment_batches b JOIN payroll_runs r ON r.tenant_id=b.tenant_id AND r.company_id=b.company_id AND r.id=b.payroll_run_id
   JOIN bank_accounts k ON k.tenant_id=b.tenant_id AND k.company_id=b.company_id AND k.id=b.bank_account_id
   WHERE b.tenant_id=@t AND b.company_id=@c AND b.id=@id
  """,c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();head=new{number=r.GetString(0),payrollRunId=r.GetGuid(1),payrollRunNumber=r.GetString(2),bankAccountId=r.GetGuid(3),bankName=r.GetString(4),bankAccountTitle=r.GetString(5),currency=r.GetString(6),amount=r.GetString(7),lineCount=r.GetInt32(8),status=r.GetString(9),createdBy=r.GetGuid(10),approvedBy=r.IsDBNull(11)?(Guid?)null:r.GetGuid(11),approvedAt=r.IsDBNull(12)?(DateTime?)null:r.GetDateTime(12)};}
  var lines=new List<object>();await using(var q=new NpgsqlCommand("""
   SELECT l.id,l.employee_number,l.employee_name,l.payment_amount::text,l.line_status,l.bank_statement_line_id,
          l.settled_by,l.settled_at,p.bank_name,p.masked_identifier
     FROM payroll_payment_batch_lines l
     LEFT JOIN employee_payment_accounts p
       ON p.tenant_id=l.tenant_id AND p.company_id=l.company_id
      AND p.id=l.employee_payment_account_id AND p.employee_id=l.employee_id
    WHERE l.tenant_id=@t AND l.company_id=@c AND l.batch_id=@id
    ORDER BY l.employee_number
  """,c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);await using var r=await q.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))lines.Add(new{id=r.GetGuid(0),employeeNumber=r.GetString(1),employeeName=r.GetString(2),amount=r.GetString(3),status=r.GetString(4),bankStatementLineId=r.IsDBNull(5)?(Guid?)null:r.GetGuid(5),settledBy=r.IsDBNull(6)?(Guid?)null:r.GetGuid(6),settledAt=r.IsDBNull(7)?(DateTime?)null:r.GetDateTime(7),bankName=r.IsDBNull(8)?null:r.GetString(8),maskedAccount=r.IsDBNull(9)?null:r.GetString(9)});}
  await tx.CommitAsync(ct);return Results.Ok(new{batch=head,lines});
 }
 private static async Task<IResult> Create(Guid companyId,Guid runId,CreatePayrollPaymentBatch input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct){
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();if(input.BankAccountId==Guid.Empty)return Results.BadRequest(new{error="حساب بانکی مقصد باید انتخاب شود."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);if(!await Perm(c,tx,t,companyId,a,"PAYROLL_PAYMENT_MANAGE",ct)||!await Perm(c,tx,t,companyId,a,"PAYROLL_BANK_ACCOUNT_READ",ct))return Results.Forbid();
  string status,currency,runNumber;decimal net;
  await using(var q=new NpgsqlCommand("SELECT run_status,currency_code,run_number,net_pay FROM payroll_runs WHERE tenant_id=@t AND company_id=@c AND id=@run FOR UPDATE",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();status=r.GetString(0);currency=r.GetString(1);runNumber=r.GetString(2);net=r.GetDecimal(3);}
  if(status!="APPROVED")return Results.Conflict(new{error="فقط اجرای حقوق تأییدشده قابل ایجاد دسته پرداخت است."});
  await using(var q=new NpgsqlCommand("SELECT 1 FROM bank_accounts WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active AND currency_code=@currency FOR KEY SHARE",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",input.BankAccountId);q.Parameters.AddWithValue("currency",currency);if(await q.ExecuteScalarAsync(ct)is null)return Results.BadRequest(new{error="حساب بانکی باید فعال و دارای ارز یکسان با اجرای حقوق باشد."});}
  await using(var q=new NpgsqlCommand("SELECT id,batch_number,batch_status FROM payroll_payment_batches WHERE tenant_id=@t AND company_id=@c AND payroll_run_id=@run",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);await using var r=await q.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct)){var id=r.GetGuid(0);var number=r.GetString(1);var existing=r.GetString(2);await r.CloseAsync();await tx.CommitAsync(ct);return Results.Ok(new{id,number,status=existing,idempotentReplay=true});}}
  var rows=new List<(Guid Result,Guid Employee,string Number,string Name,decimal Amount,string Currency,Guid PaymentAccount)>();
  await using(var q=new NpgsqlCommand("""
   SELECT r.id,r.employee_id,r.employee_number,r.employee_name,r.net_pay,r.currency_code,p.id,p.currency_code
     FROM payroll_run_employee_results r
     LEFT JOIN LATERAL(
       SELECT x.id,x.currency_code FROM employee_payment_accounts x
        WHERE x.tenant_id=r.tenant_id AND x.company_id=r.company_id AND x.employee_id=r.employee_id
          AND x.is_primary AND x.is_active ORDER BY x.created_at DESC LIMIT 1
     ) p ON true
    WHERE r.tenant_id=@t AND r.company_id=@c AND r.payroll_run_id=@run AND r.net_pay>0
    ORDER BY r.employee_number
  """,c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);
   await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))
   {
    if(r.IsDBNull(6))return Results.Conflict(new{error=$"برای پرسنل {r.GetString(2)} حساب پرداخت اصلی و فعال ثبت نشده است."});
    if(r.GetString(5)!=currency||r.GetString(7)!=currency)return Results.Conflict(new{error=$"ارز حساب پرداخت پرسنل {r.GetString(2)} با ارز اجرای حقوق یکسان نیست."});
    rows.Add((r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetDecimal(4),r.GetString(5),r.GetGuid(6)));
   }
  }
  if(rows.Count==0||rows.Any(x=>x.Currency!=currency)||rows.Sum(x=>x.Amount)!=net)return Results.Conflict(new{error="جمع خالص پرداختی ریز حقوق با سرآیند اجرا برابر نیست؛ دسته پرداخت ایجاد نشد."});
  var idNew=Guid.NewGuid();var numberNew="PAYOUT-"+runNumber;
  await using(var q=new NpgsqlCommand("INSERT INTO payroll_payment_batches(id,tenant_id,company_id,payroll_run_id,bank_account_id,batch_number,currency_code,total_amount,line_count,created_by) VALUES(@id,@t,@c,@run,@bank,@number,@currency,@amount,@count,@actor)",c,tx)){q.Parameters.AddWithValue("id",idNew);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);q.Parameters.AddWithValue("bank",input.BankAccountId);q.Parameters.AddWithValue("number",numberNew);q.Parameters.AddWithValue("currency",currency);q.Parameters.AddWithValue("amount",net);q.Parameters.AddWithValue("count",rows.Count);q.Parameters.AddWithValue("actor",a);await q.ExecuteNonQueryAsync(ct);}
  foreach(var x in rows){await using var q=new NpgsqlCommand("INSERT INTO payroll_payment_batch_lines(tenant_id,company_id,batch_id,payroll_result_id,employee_id,employee_number,employee_name,currency_code,payment_amount,employee_payment_account_id) VALUES(@t,@c,@batch,@result,@employee,@number,@name,@currency,@amount,@paymentAccount)",c,tx);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("batch",idNew);q.Parameters.AddWithValue("result",x.Result);q.Parameters.AddWithValue("employee",x.Employee);q.Parameters.AddWithValue("number",x.Number);q.Parameters.AddWithValue("name",x.Name);q.Parameters.AddWithValue("currency",x.Currency);q.Parameters.AddWithValue("amount",x.Amount);q.Parameters.AddWithValue("paymentAccount",x.PaymentAccount);await q.ExecuteNonQueryAsync(ct);}
  await Audit(c,tx,t,companyId,a,"PAYROLL_PAYMENT_BATCH_CREATED","PAYROLL_PAYMENT_BATCH",idNew,JsonSerializer.Serialize(new { payrollRunId=runId, runNumber, bankAccountId=input.BankAccountId, amount=net.ToString(System.Globalization.CultureInfo.InvariantCulture), lineCount=rows.Count }),ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/payroll/payment-batches/{idNew}",new{id=idNew,number=numberNew,status="DRAFT",currency,amount=net,lineCount=rows.Count,idempotentReplay=false});
 }
 private static async Task<IResult> Approve(Guid companyId,Guid batchId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct){
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);if(!await Perm(c,tx,t,companyId,a,"PAYROLL_PAYMENT_MANAGE",ct)||!await Perm(c,tx,t,companyId,a,"PAYROLL_BANK_ACCOUNT_READ",ct))return Results.Forbid();
  Guid maker;string status,number;int count;decimal total;
  await using(var q=new NpgsqlCommand("SELECT created_by,batch_status,batch_number,line_count,total_amount FROM payroll_payment_batches WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();maker=r.GetGuid(0);status=r.GetString(1);number=r.GetString(2);count=r.GetInt32(3);total=r.GetDecimal(4);}
  if(maker==a)return Results.Conflict(new{error="تأییدکننده دسته پرداخت نمی‌تواند ایجادکننده آن باشد."});if(status!="DRAFT")return Results.Conflict(new{error="فقط دسته پرداخت پیش‌نویس قابل تأیید است."});
  await using(var q=new NpgsqlCommand("SELECT count(*),coalesce(sum(payment_amount),0) FROM payroll_payment_batch_lines WHERE tenant_id=@t AND company_id=@c AND batch_id=@id",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);await using var r=await q.ExecuteReaderAsync(ct);await r.ReadAsync(ct);if(r.GetInt64(0)!=count||r.GetDecimal(1)!=total)return Results.Conflict(new{error="جمع ریز پرداخت با مبلغ دسته برابر نیست."});}
  await using(var q=new NpgsqlCommand("""
   SELECT count(*) FROM payroll_payment_batch_lines l
   LEFT JOIN employee_payment_accounts p
     ON p.tenant_id=l.tenant_id AND p.company_id=l.company_id AND p.id=l.employee_payment_account_id
    WHERE l.tenant_id=@t AND l.company_id=@c AND l.batch_id=@id
      AND (p.id IS NULL OR NOT p.is_active OR NOT p.is_primary OR p.currency_code<>l.currency_code)
  """,c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);
   if(Convert.ToInt32(await q.ExecuteScalarAsync(ct))>0)return Results.Conflict(new{error="حساب پرداخت یکی از کارکنان پس از ایجاد دسته تغییر کرده است؛ دسته را با حساب‌های بانکی تأییدشده دوباره ایجاد کنید."});
  }
  await using(var q=new NpgsqlCommand("UPDATE payroll_payment_batches SET batch_status='APPROVED',approved_by=@actor,approved_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id AND batch_status='DRAFT'",c,tx)){q.Parameters.AddWithValue("actor",a);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);if(await q.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new{error="وضعیت دسته پرداخت هم‌زمان تغییر کرده است."});}
  await Audit(c,tx,t,companyId,a,"PAYROLL_PAYMENT_BATCH_APPROVED","PAYROLL_PAYMENT_BATCH",batchId,JsonSerializer.Serialize(new { batchNumber=number, maker, lineCount=count, amount=total.ToString(System.Globalization.CultureInfo.InvariantCulture) }),ct);await tx.CommitAsync(ct);return Results.Ok(new{id=batchId,number,status="APPROVED",approvedBy=a});
 }
 private static async Task<IResult> Settle(Guid companyId,Guid batchId,Guid lineId,SettlePayrollPayment input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct){
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();if(input.BankStatementLineId==Guid.Empty)return Results.BadRequest(new{error="سطر صورت‌حساب بانکی برای اثبات تسویه الزامی است."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);if(!await Perm(c,tx,t,companyId,a,"PAYROLL_PAYMENT_MANAGE",ct)||!await Perm(c,tx,t,companyId,a,"BANK_READ",ct))return Results.Forbid();
  string status,number,batchCurrency;Guid bank;
  await using(var q=new NpgsqlCommand("SELECT batch_status,batch_number,bank_account_id,currency_code FROM payroll_payment_batches WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();status=r.GetString(0);number=r.GetString(1);bank=r.GetGuid(2);batchCurrency=r.GetString(3);}
  if(status is not("APPROVED" or "PARTIALLY_SETTLED"))return Results.Conflict(new{error="فقط دسته پرداخت تأییدشده و تسویه‌نشده قابل ثبت است."});
  decimal amount;string employeeNo,lineStatus;Guid? existing;
  await using(var q=new NpgsqlCommand("SELECT payment_amount,employee_number,line_status,bank_statement_line_id FROM payroll_payment_batch_lines WHERE tenant_id=@t AND company_id=@c AND batch_id=@batch AND id=@line FOR UPDATE",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("batch",batchId);q.Parameters.AddWithValue("line",lineId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();amount=r.GetDecimal(0);employeeNo=r.GetString(1);lineStatus=r.GetString(2);existing=r.IsDBNull(3)?null:r.GetGuid(3);}
  if(lineStatus=="SETTLED"&&existing==input.BankStatementLineId){await tx.CommitAsync(ct);return Results.Ok(new{id=lineId,status="SETTLED",idempotentReplay=true});}if(lineStatus!="PENDING")return Results.Conflict(new{error="این ردیف قبلاً تعیین تکلیف شده است."});
  string bankCurrency,bankReference;decimal bankAmount;
  await using(var q=new NpgsqlCommand("SELECT k.currency_code,l.amount,l.bank_reference FROM bank_statement_lines l JOIN bank_statements s ON s.tenant_id=l.tenant_id AND s.company_id=l.company_id AND s.id=l.statement_id JOIN bank_accounts k ON k.tenant_id=s.tenant_id AND k.company_id=s.company_id AND k.id=s.bank_account_id WHERE l.tenant_id=@t AND l.company_id=@c AND l.id=@line AND s.bank_account_id=@bank FOR UPDATE OF l",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("line",input.BankStatementLineId);q.Parameters.AddWithValue("bank",bank);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.Conflict(new{error="سطر بانکی به حساب بانکی انتخاب‌شده برای این دسته تعلق ندارد."});bankCurrency=r.GetString(0);bankAmount=r.GetDecimal(1);bankReference=r.GetString(2);}
  if(bankCurrency!=batchCurrency||bankAmount!=-amount)return Results.Conflict(new{error="مبلغ خروجی و ارز سطر صورت‌حساب باید دقیقاً با خالص پرداخت این کارمند برابر باشد."});
  await using(var q=new NpgsqlCommand("SELECT 1 FROM bank_reconciliation_matches WHERE tenant_id=@t AND company_id=@c AND bank_statement_line_id=@line UNION ALL SELECT 1 FROM payroll_payment_batch_lines WHERE tenant_id=@t AND company_id=@c AND bank_statement_line_id=@line LIMIT 1",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("line",input.BankStatementLineId);if(await q.ExecuteScalarAsync(ct)is not null)return Results.Conflict(new{error="این سطر بانکی قبلاً در مغایرت‌گیری یا تسویه حقوق استفاده شده است."});}
  await using(var q=new NpgsqlCommand("UPDATE payroll_payment_batch_lines SET line_status='SETTLED',bank_statement_line_id=@statement,settled_by=@actor,settled_at=now() WHERE tenant_id=@t AND company_id=@c AND batch_id=@batch AND id=@line AND line_status='PENDING'",c,tx)){q.Parameters.AddWithValue("statement",input.BankStatementLineId);q.Parameters.AddWithValue("actor",a);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("batch",batchId);q.Parameters.AddWithValue("line",lineId);if(await q.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new{error="وضعیت ردیف پرداخت هم‌زمان تغییر کرده است."});}
  int settled,pending;await using(var q=new NpgsqlCommand("SELECT count(*) FILTER(WHERE line_status='SETTLED')::int,count(*) FILTER(WHERE line_status='PENDING')::int FROM payroll_payment_batch_lines WHERE tenant_id=@t AND company_id=@c AND batch_id=@batch",c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("batch",batchId);await using var r=await q.ExecuteReaderAsync(ct);await r.ReadAsync(ct);settled=r.GetInt32(0);pending=r.GetInt32(1);}
  var next=pending==0?"SETTLED":"PARTIALLY_SETTLED";await using(var q=new NpgsqlCommand("UPDATE payroll_payment_batches SET batch_status=@status WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx)){q.Parameters.AddWithValue("status",next);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);await q.ExecuteNonQueryAsync(ct);}
  await Audit(c,tx,t,companyId,a,"PAYROLL_PAYMENT_LINE_SETTLED","PAYROLL_PAYMENT_LINE",lineId,JsonSerializer.Serialize(new { batchNumber=number, employeeNumber=employeeNo, bankStatementLineId=input.BankStatementLineId, bankReference, amount=amount.ToString(System.Globalization.CultureInfo.InvariantCulture), settledCount=settled, pendingCount=pending }),ct);
  await tx.CommitAsync(ct);return Results.Ok(new{id=lineId,status="SETTLED",batchStatus=next,bankStatementLineId=input.BankStatementLineId,idempotentReplay=false});
 }
}
public sealed record CreatePayrollPaymentBatch(Guid BankAccountId);
public sealed record SettlePayrollPayment(Guid BankStatementLineId);
