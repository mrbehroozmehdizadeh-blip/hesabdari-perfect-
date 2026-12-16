using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;

public static class PayrollPaymentAccountEndpoints
{
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/payroll").RequireAuthorization();
  g.MapGet("/employees/{employeeId:guid}/payment-accounts",List);
  g.MapPost("/employees/{employeeId:guid}/payment-accounts",Create);
  g.MapGet("/payment-batches/{batchId:guid}/payment-instructions.csv",ExportInstructions);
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
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string eventType,Guid entityId,object payload,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,'EMPLOYEE_PAYMENT_ACCOUNT',@id,@payload::jsonb)",c,tx);
  q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",company);q.Parameters.AddWithValue("a",actor);q.Parameters.AddWithValue("type",eventType);q.Parameters.AddWithValue("id",entityId);q.Parameters.AddWithValue("payload",JsonSerializer.Serialize(payload));
  await q.ExecuteNonQueryAsync(ct);
 }
 private static bool TryActiveKey(out string version,out byte[] key)
 {
  version=Environment.GetEnvironmentVariable("PAYROLL_BANK_ENCRYPTION_ACTIVE_KEY_VERSION")??"";
  key=[];
  var raw=Environment.GetEnvironmentVariable("PAYROLL_BANK_ENCRYPTION_KEYS");
  if(string.IsNullOrWhiteSpace(version)||string.IsNullOrWhiteSpace(raw))return false;
  try
  {
   using var doc=JsonDocument.Parse(raw);
   if(!doc.RootElement.TryGetProperty(version,out var value)||value.ValueKind!=JsonValueKind.String)return false;
   key=Convert.FromBase64String(value.GetString()??"");
   return key.Length==32;
  }
  catch{return false;}
 }
 private static bool TryKey(string version,out byte[] key)
 {
  key=[];
  var raw=Environment.GetEnvironmentVariable("PAYROLL_BANK_ENCRYPTION_KEYS");
  if(string.IsNullOrWhiteSpace(raw))return false;
  try
  {
   using var doc=JsonDocument.Parse(raw);
   if(!doc.RootElement.TryGetProperty(version,out var value)||value.ValueKind!=JsonValueKind.String)return false;
   key=Convert.FromBase64String(value.GetString()??"");
   return key.Length==32;
  }
  catch{return false;}
 }
 private static byte[] Aad(Guid tenant,Guid company,Guid employee,Guid account,string version)
  =>Encoding.UTF8.GetBytes($"{tenant:D}|{company:D}|{employee:D}|{account:D}|{version}");
 private static string Mask(string value)
 {
  var normalized=new string(value.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
  return normalized.Length<=4?normalized:new string('*',normalized.Length-4)+normalized[^4..];
 }
 private static string Csv(string value)
 {
  // Quoting alone does not prevent spreadsheet formula injection.
  var safe=value.Length>0&&(value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') ? "'"+value : value;
  return "\""+safe.Replace("\"","\"\"")+"\"";
 }
 private static async Task<IResult> List(Guid companyId,Guid employeeId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PAYROLL_BANK_ACCOUNT_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("SELECT id,country_code,currency_code,bank_name,masked_identifier,is_primary,is_active,created_at FROM employee_payment_accounts WHERE tenant_id=@t AND company_id=@c AND employee_id=@e ORDER BY created_at DESC",c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("e",employeeId);await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),country=r.GetString(1),currency=r.GetString(2),bankName=r.GetString(3),maskedIdentifier=r.GetString(4),isPrimary=r.GetBoolean(5),isActive=r.GetBoolean(6),createdAt=r.GetDateTime(7)});
  }
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }
 private static async Task<IResult> Create(Guid companyId,Guid employeeId,CreateEmployeePaymentAccount input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  var country=input.CountryCode?.Trim().ToUpperInvariant();var currency=input.CurrencyCode?.Trim().ToUpperInvariant();var bank=input.BankName?.Trim();
  var identifier=new string((input.AccountIdentifier??"").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
  if(country is null||country.Length!=2||!country.All(char.IsAsciiLetter)||currency is null||currency.Length!=3||!currency.All(char.IsAsciiLetter)||
     string.IsNullOrWhiteSpace(bank)||bank.Length>160||identifier.Length<5||identifier.Length>80)
   return Results.BadRequest(new{error="کشور، ارز، نام بانک و شناسه حساب معتبر الزامی است."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PAYROLL_BANK_ACCOUNT_MANAGE",ct))return Results.Forbid();
  if(!TryActiveKey(out var version,out var key))return Results.Problem(statusCode:503,title:"کلید رمزنگاری حساب‌های بانکی پرسنل روی سرور پیکربندی نشده یا معتبر نیست.");
  await using(var q=new NpgsqlCommand("SELECT 1 FROM employees WHERE tenant_id=@t AND company_id=@c AND id=@e AND employee_status='ACTIVE'",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("e",employeeId);if(await q.ExecuteScalarAsync(ct)is null)return Results.NotFound();}
  var id=Guid.NewGuid();var nonce=RandomNumberGenerator.GetBytes(12);var tag=new byte[16];var cipher=new byte[Encoding.UTF8.GetByteCount(identifier)];
  using(var aes=new AesGcm(key,16))aes.Encrypt(nonce,Encoding.UTF8.GetBytes(identifier),cipher,tag,Aad(t,companyId,employeeId,id,version));
  await using(var q=new NpgsqlCommand("UPDATE employee_payment_accounts SET is_active=false WHERE tenant_id=@t AND company_id=@c AND employee_id=@e AND is_primary AND is_active",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("e",employeeId);await q.ExecuteNonQueryAsync(ct);}
  await using(var q=new NpgsqlCommand("INSERT INTO employee_payment_accounts(id,tenant_id,company_id,employee_id,country_code,currency_code,bank_name,masked_identifier,account_identifier_ciphertext,encryption_nonce,encryption_tag,key_version,is_primary,is_active,created_by) VALUES(@id,@t,@c,@e,@country,@currency,@bank,@masked,@cipher,@nonce,@tag,@version,true,true,@actor)",c,tx))
  {
   q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("e",employeeId);
   q.Parameters.AddWithValue("country",country);q.Parameters.AddWithValue("currency",currency);q.Parameters.AddWithValue("bank",bank!);q.Parameters.AddWithValue("masked",Mask(identifier));
   q.Parameters.AddWithValue("cipher",cipher);q.Parameters.AddWithValue("nonce",nonce);q.Parameters.AddWithValue("tag",tag);q.Parameters.AddWithValue("version",version);q.Parameters.AddWithValue("actor",a);
   await q.ExecuteNonQueryAsync(ct);
  }
  await Audit(c,tx,t,companyId,a,"EMPLOYEE_PAYMENT_ACCOUNT_CREATED",id,new{employeeId,country,currency,bankName=bank,maskedIdentifier=Mask(identifier),keyVersion=version},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/payroll/employees/{employeeId}/payment-accounts/{id}",new{id,employeeId,country,currency,bankName=bank,maskedIdentifier=Mask(identifier),isPrimary=true,isActive=true});
 }
 private static async Task<IResult> ExportInstructions(Guid companyId,Guid batchId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PAYROLL_PAYMENT_MANAGE",ct)||
     !await AuthorizationQueries.HasPermission(c,tx,t,companyId,a,"PAYROLL_BANK_ACCOUNT_READ",ct))return Results.Forbid();
  if(!TryActiveKey(out _,out _))return Results.Problem(statusCode:503,title:"کلید رمزنگاری حساب‌های بانکی پرسنل روی سرور پیکربندی نشده یا معتبر نیست.");
  string batchNumber,batchCurrency,batchStatus;
  await using(var q=new NpgsqlCommand("SELECT batch_number,currency_code,batch_status FROM payroll_payment_batches WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",batchId);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return Results.NotFound();batchNumber=r.GetString(0);batchCurrency=r.GetString(1);batchStatus=r.GetString(2);}
  if(batchStatus is not("APPROVED" or "PARTIALLY_SETTLED"))return Results.Conflict(new{error="فقط دسته پرداخت تأییدشده و دارای ردیف تسویه‌نشده قابل خروجی است."});
  var rows=new List<(string Number,string Name,Guid EmployeeId,Guid AccountId,string Bank,string Country,string Currency,byte[] Cipher,byte[] Nonce,byte[] Tag,string Version,string Amount)>();
  await using(var q=new NpgsqlCommand("""
   SELECT l.employee_number,l.employee_name,l.employee_id,p.id,p.bank_name,p.country_code,p.currency_code,p.account_identifier_ciphertext,
          p.encryption_nonce,p.encryption_tag,p.key_version,l.payment_amount::text
     FROM payroll_payment_batch_lines l
     LEFT JOIN LATERAL(
       SELECT * FROM employee_payment_accounts x
        WHERE x.tenant_id=l.tenant_id AND x.company_id=l.company_id AND x.employee_id=l.employee_id
          AND x.is_primary AND x.is_active ORDER BY x.created_at DESC LIMIT 1
     ) p ON true
    WHERE l.tenant_id=@t AND l.company_id=@c AND l.batch_id=@batch AND l.line_status='PENDING'
    ORDER BY l.employee_number
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("batch",batchId);await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))
   {
    if(r.IsDBNull(7)||r.IsDBNull(3))return Results.Conflict(new{error=$"برای پرسنل {r.GetString(0)} حساب پرداخت فعال ثبت نشده است."});
    if(r.GetString(6)!=batchCurrency)return Results.Conflict(new{error=$"ارز حساب پرداخت پرسنل {r.GetString(0)} با ارز دسته پرداخت یکسان نیست."});
    rows.Add((r.GetString(0),r.GetString(1),r.GetGuid(2),r.GetGuid(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetFieldValue<byte[]>(7),r.GetFieldValue<byte[]>(8),r.GetFieldValue<byte[]>(9),r.GetString(10),r.GetString(11)));
   }
  }
  if(rows.Count==0)return Results.Conflict(new{error="هیچ ردیف تسویه‌نشده‌ای برای خروجی وجود ندارد."});
  var sb=new StringBuilder();sb.AppendLine("Employee Number,Employee Name,Bank,Country,Account Identifier,Amount,Currency,Payment Reference");
  foreach(var x in rows)
  {
   if(!TryKey(x.Version,out var key))return Results.Problem(statusCode:503,title:$"کلید رمزنگاری نسخه {x.Version} در حلقه کلیدهای سرور موجود نیست.");
   var plain=new byte[x.Cipher.Length];
   try{using var aes=new AesGcm(key,16);aes.Decrypt(x.Nonce,x.Cipher,x.Tag,plain,Aad(t,companyId,x.EmployeeId,x.AccountId,x.Version));}
   catch(CryptographicException){return Results.Problem(statusCode:500,title:"بازیابی امن شناسه حساب بانکی ناموفق بود؛ خروجی تولید نشد.");}
   var account=Encoding.UTF8.GetString(plain);
   sb.AppendLine(string.Join(",",new[]{x.Number,x.Name,x.Bank,x.Country,account,x.Amount,x.Currency,batchNumber}.Select(Csv)));
  }
  await Audit(c,tx,t,companyId,a,"PAYROLL_PAYMENT_INSTRUCTIONS_EXPORTED",batchId,new{batchNumber,lineCount=rows.Count,format="GENERIC_CSV_NOT_BANK_UPLOAD"},ct);
  await tx.CommitAsync(ct);
  return Results.File(new UTF8Encoding(true).GetBytes(sb.ToString()),"text/csv",$"{batchNumber}-payment-instructions.csv");
 }
}
public sealed record CreateEmployeePaymentAccount(string? CountryCode,string? CurrencyCode,string? BankName,string? AccountIdentifier);
