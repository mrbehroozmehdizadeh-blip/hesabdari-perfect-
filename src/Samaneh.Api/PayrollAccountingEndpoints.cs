using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

public static class PayrollAccountingEndpoints
{
 private static readonly string[] Roles = [
  "PAYROLL_EXPENSE","EMPLOYER_CONTRIBUTION_EXPENSE","NET_PAYABLE",
  "EMPLOYEE_DEDUCTIONS_PAYABLE","INCOME_TAX_PAYABLE","EMPLOYER_CONTRIBUTIONS_PAYABLE"
 ];
 private sealed record Mapping(string Role,Guid AccountId,string Code,string Name);
 private sealed record CostCenterTotal(Guid Center,decimal Earnings,decimal Employer);
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/payroll").RequireAuthorization();
  g.MapGet("/account-mappings",ListMappings);
  g.MapGet("/account-candidates",ListAccountCandidates);
  g.MapPut("/account-mappings/{role}",SetMapping);
  g.MapPost("/runs/{runId:guid}/journal-draft",CreateJournalDraft);
  g.MapGet("/runs/{runId:guid}/journal-draft",GetJournalDraft);
 }
 private static bool Identity(ClaimsPrincipal p,out Guid t,out Guid a)
 {
  t=Guid.Empty;a=Guid.Empty;
  return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out t)&&
   Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out a);
 }
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("SELECT set_config('app.tenant_id',@t,true)",c,tx);
  q.Parameters.AddWithValue("t",t.ToString());await q.ExecuteNonQueryAsync(ct);
 }
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid a,string type,string entity,Guid id,object payload,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@p::jsonb)",c,tx);
  q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("a",a);
  q.Parameters.AddWithValue("type",type);q.Parameters.AddWithValue("entity",entity);q.Parameters.AddWithValue("id",id);
  q.Parameters.AddWithValue("p",System.Text.Json.JsonSerializer.Serialize(payload));await q.ExecuteNonQueryAsync(ct);
 }
 private static async Task<bool> Permission(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid a,string p,CancellationToken ct)
  => await AuthorizationQueries.HasPermission(c,tx,t,co,a,p,ct);
 private static async Task<IResult> ListAccountCandidates(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"ACCOUNTS_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("SELECT id,account_code,account_name,account_class,normal_balance FROM accounts WHERE tenant_id=@t AND company_id=@c AND is_active AND is_postable AND detail_mode='NONE' AND ((account_class='EXPENSE' AND normal_balance='DEBIT') OR (account_class='LIABILITY' AND normal_balance='CREDIT')) ORDER BY account_code",c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),accountClass=r.GetString(3),normalBalance=r.GetString(4)});
  }
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> ListMappings(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("SELECT m.mapping_role,m.account_id,x.account_code,x.account_name FROM payroll_account_mappings m JOIN accounts x ON x.tenant_id=m.tenant_id AND x.company_id=m.company_id AND x.id=m.account_id WHERE m.tenant_id=@t AND m.company_id=@c ORDER BY m.mapping_role",c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))rows.Add(new{role=r.GetString(0),accountId=r.GetGuid(1),accountCode=r.GetString(2),accountName=r.GetString(3)});
  }
  await tx.CommitAsync(ct);return Results.Ok(new{requiredRoles=Roles,mappings=rows});
 }
 private static async Task<IResult> SetMapping(Guid companyId,string role,PayrollAccountMappingInput input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  role=role.Trim().ToUpperInvariant();
  if(!Roles.Contains(role)||input.AccountId==Guid.Empty)return Results.BadRequest(new{error="نقش اتصال یا شناسه حساب معتبر نیست."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct))return Results.Forbid();
  var isExpense=role is "PAYROLL_EXPENSE" or "EMPLOYER_CONTRIBUTION_EXPENSE";
  var sql=isExpense
   ?"SELECT 1 FROM accounts WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active AND is_postable AND detail_mode='NONE' AND account_class='EXPENSE' AND normal_balance='DEBIT'"
   :"SELECT 1 FROM accounts WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active AND is_postable AND detail_mode='NONE' AND account_class='LIABILITY' AND normal_balance='CREDIT'";
  await using(var q=new NpgsqlCommand(sql,c,tx)){q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",input.AccountId);if(await q.ExecuteScalarAsync(ct)is null)return Results.BadRequest(new{error=isExpense?"حساب هزینه باید فعال، قابل ثبت و دارای ماهیت بدهکار باشد.":"حساب بدهی باید فعال، قابل ثبت و دارای ماهیت بستانکار باشد."});}
  var id=Guid.NewGuid();
  try
  {
   await using var q=new NpgsqlCommand("INSERT INTO payroll_account_mappings(id,tenant_id,company_id,mapping_role,account_id,created_by,updated_by) VALUES(@id,@t,@c,@role,@account,@actor,@actor) ON CONFLICT(tenant_id,company_id,mapping_role) DO UPDATE SET account_id=EXCLUDED.account_id,updated_by=EXCLUDED.updated_by,updated_at=now() RETURNING id",c,tx);
   q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("role",role);q.Parameters.AddWithValue("account",input.AccountId);q.Parameters.AddWithValue("actor",a);id=(Guid)(await q.ExecuteScalarAsync(ct))!;
  }
  catch(PostgresException e)when(e.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="این حساب قبلاً به نقش دیگری در اتصالات حقوق اختصاص یافته است."});}
  await Audit(c,tx,t,companyId,a,"PAYROLL_ACCOUNT_MAPPING_CHANGED","PAYROLL_ACCOUNT_MAPPING",id,new{role,accountId=input.AccountId},ct);
  await tx.CommitAsync(ct);return Results.Ok(new{role,accountId=input.AccountId});
 }
 private static async Task<IResult> GetJournalDraft(Guid companyId,Guid runId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct))return Results.Forbid();
  await using var q=new NpgsqlCommand("SELECT j.id,j.entry_number,j.entry_status,j.entry_date,j.currency_code,COALESCE(sum(l.debit_amount),0)::text,COALESCE(sum(l.credit_amount),0)::text FROM journal_entries j LEFT JOIN journal_lines l ON l.tenant_id=j.tenant_id AND l.company_id=j.company_id AND l.journal_entry_id=j.id WHERE j.tenant_id=@t AND j.company_id=@c AND j.source_payroll_run_id=@run GROUP BY j.id",c,tx);
  q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);
  await using var r=await q.ExecuteReaderAsync(ct);
  if(!await r.ReadAsync(ct))return Results.NotFound();
  var result=new{id=r.GetGuid(0),number=r.GetString(1),status=r.GetString(2),date=r.GetFieldValue<DateOnly>(3),currency=r.GetString(4),debit=r.GetString(5),credit=r.GetString(6)};
  await r.CloseAsync();await tx.CommitAsync(ct);return Results.Ok(result);
 }
 private static async Task<IResult> CreateJournalDraft(Guid companyId,Guid runId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct)||!await Permission(c,tx,t,companyId,a,"JOURNALS_CREATE",ct))return Results.Forbid();
  string status,currency,runNumber,payrollPeriodStatus,fiscalPeriodStatus;Guid fiscalPeriod;DateOnly date;decimal gross,deductions,tax,employer,net;
  await using(var q=new NpgsqlCommand("""
   SELECT r.run_status,r.currency_code,r.run_number,r.gross_earnings,r.employee_deductions,r.income_tax,
          r.employer_contributions,r.net_pay,p.fiscal_period_id,p.period_end,p.period_status,f.period_status
     FROM payroll_runs r JOIN payroll_periods p ON p.tenant_id=r.tenant_id AND p.company_id=r.company_id AND p.id=r.payroll_period_id
     JOIN fiscal_periods f ON f.tenant_id=p.tenant_id AND f.company_id=p.company_id AND f.id=p.fiscal_period_id
    WHERE r.tenant_id=@t AND r.company_id=@c AND r.id=@run
    FOR UPDATE OF r,p,f
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);
   await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();
   status=r.GetString(0);currency=r.GetString(1);runNumber=r.GetString(2);gross=r.GetDecimal(3);deductions=r.GetDecimal(4);
   tax=r.GetDecimal(5);employer=r.GetDecimal(6);net=r.GetDecimal(7);fiscalPeriod=r.GetGuid(8);date=r.GetFieldValue<DateOnly>(9);payrollPeriodStatus=r.GetString(10);fiscalPeriodStatus=r.GetString(11);
   if(status!="APPROVED"||payrollPeriodStatus!="OPEN"||fiscalPeriodStatus!="OPEN")return Results.Conflict(new{error="فقط حقوق تأییدشده در دوره مالی باز قابل تبدیل به پیش‌نویس سند است."});
  }
  await using(var q=new NpgsqlCommand("SELECT id,entry_number,entry_status FROM journal_entries WHERE tenant_id=@t AND company_id=@c AND source_payroll_run_id=@run",c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);
   await using var r=await q.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct)){var id=r.GetGuid(0);var existingNumber=r.GetString(1);var existingStatus=r.GetString(2);await r.CloseAsync();await tx.CommitAsync(ct);return Results.Ok(new{id,number=existingNumber,status=existingStatus,idempotentReplay=true});}
  }
  var mapping=new Dictionary<string,Guid>();
  await using(var q=new NpgsqlCommand("SELECT mapping_role,account_id FROM payroll_account_mappings WHERE tenant_id=@t AND company_id=@c",c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))mapping[r.GetString(0)]=r.GetGuid(1);
  }
  if(Roles.Any(x=>!mapping.ContainsKey(x)))return Results.Conflict(new{error="تمام شش اتصال حساب حقوق و دستمزد باید پیش از تولید سند تنظیم شوند.",missing=Roles.Where(x=>!mapping.ContainsKey(x))});
  var centers=new List<CostCenterTotal>();
  await using(var q=new NpgsqlCommand("SELECT cost_center_id,sum(earnings_total),sum(employer_contributions) FROM payroll_run_employee_results WHERE tenant_id=@t AND company_id=@c AND payroll_run_id=@run GROUP BY cost_center_id ORDER BY cost_center_id",c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("run",runId);await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))centers.Add(new(r.GetGuid(0),r.GetDecimal(1),r.GetDecimal(2)));
  }
  if(centers.Count==0||centers.Any(x=>x.Earnings<0||x.Employer<0)||centers.Sum(x=>x.Earnings)!=gross||centers.Sum(x=>x.Employer)!=employer)
   return Results.Conflict(new{error="جمع ریز حقوق کارکنان با جمع‌های سرآیند اجرا برابر نیست؛ تولید سند متوقف شد."});
  if(gross+employer!=net+deductions+tax+employer||gross<0||employer<0||net<0||deductions<0||tax<0)
   return Results.Conflict(new{error="معادله تراز حقوق و دستمزد برقرار نیست؛ تولید سند متوقف شد."});
  var lines=new List<(Guid Account,decimal Debit,decimal Credit,Guid? Center,string Description)>();
  foreach(var x in centers.Where(x=>x.Earnings>0))lines.Add((mapping["PAYROLL_EXPENSE"],x.Earnings,0,x.Center,"هزینه حقوق و مزایای کارکنان"));
  foreach(var x in centers.Where(x=>x.Employer>0))lines.Add((mapping["EMPLOYER_CONTRIBUTION_EXPENSE"],x.Employer,0,x.Center,"هزینه سهم کارفرما"));
  if(net>0)lines.Add((mapping["NET_PAYABLE"],0,net,null,"خالص حقوق پرداختنی"));
  if(deductions>0)lines.Add((mapping["EMPLOYEE_DEDUCTIONS_PAYABLE"],0,deductions,null,"کسورات کارکنان پرداختنی"));
  if(tax>0)lines.Add((mapping["INCOME_TAX_PAYABLE"],0,tax,null,"مالیات حقوق پرداختنی"));
  if(employer>0)lines.Add((mapping["EMPLOYER_CONTRIBUTIONS_PAYABLE"],0,employer,null,"بیمه و سهم کارفرما پرداختنی"));
  if(lines.Count<2||lines.Sum(x=>x.Debit)!=lines.Sum(x=>x.Credit))return Results.Conflict(new{error="سند حاصل متوازن نیست؛ هیچ سندی ایجاد نشد."});
  var ids=lines.Select(x=>x.Account).Distinct().ToArray();
  await using(var q=new NpgsqlCommand("SELECT count(*) FROM accounts WHERE tenant_id=@t AND company_id=@c AND id=ANY(@ids) AND is_active AND is_postable AND detail_mode='NONE'",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("ids",ids);if(Convert.ToInt32(await q.ExecuteScalarAsync(ct))!=ids.Length)return Results.Conflict(new{error="یکی از حساب‌های متصل‌شده دیگر فعال و قابل ثبت نیست."});}
  var journalId=Guid.NewGuid();var number="PAY-"+runId.ToString("N")[..16].ToUpperInvariant();
  var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{runId:N}|{gross}|{deductions}|{tax}|{employer}|{net}"))).ToLowerInvariant();
  await using(var q=new NpgsqlCommand("INSERT INTO journal_entries(id,tenant_id,company_id,fiscal_period_id,entry_number,entry_date,currency_code,entry_status,description,idempotency_key,request_fingerprint,created_by,source_payroll_run_id) VALUES(@id,@t,@c,@period,@number,@date,@currency,'DRAFT',@description,@key,@fingerprint,@actor,@run)",c,tx))
  {
   q.Parameters.AddWithValue("id",journalId);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("period",fiscalPeriod);
   q.Parameters.AddWithValue("number",number);q.Parameters.AddWithValue("date",date);q.Parameters.AddWithValue("currency",currency);
   q.Parameters.AddWithValue("description",$"پیش‌نویس سند حقوق و دستمزد - {runNumber}");q.Parameters.AddWithValue("key",$"PAYROLL-JOURNAL:{runId:N}");
   q.Parameters.AddWithValue("fingerprint",fingerprint);q.Parameters.AddWithValue("actor",a);q.Parameters.AddWithValue("run",runId);await q.ExecuteNonQueryAsync(ct);
  }
  for(var i=0;i<lines.Count;i++)
  {
   var x=lines[i];await using var q=new NpgsqlCommand("INSERT INTO journal_lines(tenant_id,company_id,journal_entry_id,line_number,account_id,debit_amount,credit_amount,description,cost_center_id) VALUES(@t,@c,@j,@n,@account,@debit,@credit,@desc,@center)",c,tx);
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("j",journalId);q.Parameters.AddWithValue("n",i+1);
   q.Parameters.AddWithValue("account",x.Account);q.Parameters.AddWithValue("debit",x.Debit);q.Parameters.AddWithValue("credit",x.Credit);
   q.Parameters.AddWithValue("desc",x.Description);q.Parameters.AddWithValue("center",(object?)x.Center??DBNull.Value);await q.ExecuteNonQueryAsync(ct);
  }
  await Audit(c,tx,t,companyId,a,"PAYROLL_JOURNAL_DRAFT_CREATED","JOURNAL_ENTRY",journalId,new{payrollRunId=runId,runNumber,number,debit=lines.Sum(x=>x.Debit),credit=lines.Sum(x=>x.Credit)},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/payroll/runs/{runId}/journal-draft",new{id=journalId,number,status="DRAFT",currency,date,debit=lines.Sum(x=>x.Debit),credit=lines.Sum(x=>x.Credit),idempotentReplay=false});
 }
}
public sealed record PayrollAccountMappingInput(Guid AccountId);
