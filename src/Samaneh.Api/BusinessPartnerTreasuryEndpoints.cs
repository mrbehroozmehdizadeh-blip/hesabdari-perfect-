using System.Globalization;
using System.Security.Claims;
using Npgsql;

public static class BusinessPartnerTreasuryEndpoints
{
 public static void Map(WebApplication app)
 {
  var partners=app.MapGroup("/api/companies/{companyId:guid}/partners").RequireAuthorization();
  partners.MapGet("/",async Task<IResult>(Guid companyId,string? q,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
   if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PARTNERS_READ",ct))return Results.Forbid();
   await using var cmd=new NpgsqlCommand("""
    SELECT id,partner_code,display_name,partner_type,national_id,economic_code,phone,email,address,is_active
      FROM business_partners WHERE tenant_id=@t AND company_id=@c
       AND (@q::text IS NULL OR partner_code ILIKE @pattern OR display_name ILIKE @pattern OR coalesce(national_id,'') ILIKE @pattern)
     ORDER BY display_name,id LIMIT 250
    """,c,tx);
   cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
   cmd.Parameters.AddWithValue("q",(object?)q?.Trim()??DBNull.Value);cmd.Parameters.AddWithValue("pattern","%"+(q?.Trim()??"")+"%");
   var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))
    rows.Add(new{id=r.GetGuid(0),code=r.GetString(1),name=r.GetString(2),type=r.GetString(3),nationalId=r.IsDBNull(4)?null:r.GetString(4),
     economicCode=r.IsDBNull(5)?null:r.GetString(5),phone=r.IsDBNull(6)?null:r.GetString(6),email=r.IsDBNull(7)?null:r.GetString(7),
     address=r.IsDBNull(8)?null:r.GetString(8),isActive=r.GetBoolean(9)});
   await tx.CommitAsync(ct);return Results.Ok(rows);
  });
  partners.MapPost("/",async Task<IResult>(Guid companyId,CreateBusinessPartner input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
   var code=input.Code?.Trim();var name=input.Name?.Trim();var type=input.Type?.Trim().ToUpperInvariant();
   if(string.IsNullOrWhiteSpace(code)||code.Length>40||string.IsNullOrWhiteSpace(name)||name.Length>200||
    !new[]{"CUSTOMER","SUPPLIER","BOTH"}.Contains(type))return Results.ValidationProblem(new Dictionary<string,string[]>{{"partner",["کد، نام یا نوع طرف حساب معتبر نیست."]}});
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
   if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PARTNERS_MANAGE",ct))return Results.Forbid();
   var id=Guid.NewGuid();
   try{
    await using var cmd=new NpgsqlCommand("""
     INSERT INTO business_partners(id,tenant_id,company_id,partner_code,display_name,partner_type,national_id,economic_code,phone,email,address,created_by)
     VALUES(@id,@t,@c,@code,@name,@type,@national,@economic,@phone,@email,@address,@actor)
    """,c,tx);
    cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
    cmd.Parameters.AddWithValue("code",code!);cmd.Parameters.AddWithValue("name",name!);cmd.Parameters.AddWithValue("type",type!);
    Add(cmd,"national",input.NationalId);Add(cmd,"economic",input.EconomicCode);Add(cmd,"phone",input.Phone);Add(cmd,"email",input.Email);Add(cmd,"address",input.Address);cmd.Parameters.AddWithValue("actor",actor);
    await cmd.ExecuteNonQueryAsync(ct);
   }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="کد طرف حساب یا شناسه ملی فعال تکراری است."});}
   await Audit(c,tx,tenant,companyId,actor,"BUSINESS_PARTNER_CREATED","BUSINESS_PARTNER",id,new{code,name,type},ct);await tx.CommitAsync(ct);
   return Results.Created($"/api/companies/{companyId}/partners/{id}",new{id,code,name,type,isActive=true});
  });
  partners.MapPatch("/{partnerId:guid}/active",async Task<IResult>(Guid companyId,Guid partnerId,SetActive input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
   if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"PARTNERS_MANAGE",ct))return Results.Forbid();
   await using var cmd=new NpgsqlCommand("UPDATE business_partners SET is_active=@active,updated_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id RETURNING partner_code",c,tx);
   cmd.Parameters.AddWithValue("active",input.IsActive);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",partnerId);
   var code=await cmd.ExecuteScalarAsync(ct) as string;if(code is null)return Results.NotFound();
   await Audit(c,tx,tenant,companyId,actor,"BUSINESS_PARTNER_ACTIVE_CHANGED","BUSINESS_PARTNER",partnerId,new{isActive=input.IsActive},ct);
   await tx.CommitAsync(ct);return Results.Ok(new{id=partnerId,code,isActive=input.IsActive});
  });

  var treasury=app.MapGroup("/api/companies/{companyId:guid}/treasury/instruments").RequireAuthorization();
  treasury.MapGet("/",async Task<IResult>(Guid companyId,string? type,string? status,DateOnly? fromDate,DateOnly? toDate,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
   if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_READ",ct))return Results.Forbid();
   await using var cmd=new NpgsqlCommand("""
    SELECT i.id,i.instrument_type,i.instrument_number,i.bank_name,i.account_number_masked,i.issue_date,i.due_date,
      i.amount::text,i.currency_code,i.instrument_status,i.description,p.id,p.partner_code,p.display_name
     FROM treasury_instruments i JOIN business_partners p ON p.tenant_id=i.tenant_id AND p.company_id=i.company_id AND p.id=i.partner_id
     WHERE i.tenant_id=@t AND i.company_id=@c AND (@type IS NULL OR i.instrument_type=@type)
      AND (@status IS NULL OR i.instrument_status=@status) AND (@from IS NULL OR i.due_date>=@from)
      AND (@to IS NULL OR i.due_date<=@to)
     ORDER BY i.due_date,i.created_at DESC LIMIT 500
    """,c,tx);
   cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
   cmd.Parameters.AddWithValue("type",(object?)Normalize(type)??DBNull.Value);cmd.Parameters.AddWithValue("status",(object?)Normalize(status)??DBNull.Value);
   cmd.Parameters.AddWithValue("from",(object?)fromDate??DBNull.Value);cmd.Parameters.AddWithValue("to",(object?)toDate??DBNull.Value);
   var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))
    rows.Add(new{id=r.GetGuid(0),type=r.GetString(1),number=r.GetString(2),bankName=r.GetString(3),accountNumberMasked=r.IsDBNull(4)?null:r.GetString(4),
     issueDate=r.GetFieldValue<DateOnly>(5),dueDate=r.GetFieldValue<DateOnly>(6),amount=r.GetString(7),currencyCode=r.GetString(8).Trim(),
     status=r.GetString(9),description=r.GetString(10),partnerId=r.GetGuid(11),partnerCode=r.GetString(12),partnerName=r.GetString(13)});
   await tx.CommitAsync(ct);return Results.Ok(rows);
  });
  treasury.MapPost("/",async Task<IResult>(Guid companyId,CreateTreasuryInstrument input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
   var type=Normalize(input.Type);var number=input.Number?.Trim();var bank=input.BankName?.Trim();var currency=Normalize(input.CurrencyCode);
   if(type is not ("RECEIVED" or "PAYABLE")||string.IsNullOrWhiteSpace(number)||number.Length>80||string.IsNullOrWhiteSpace(bank)||bank.Length>120||
      !decimal.TryParse(input.Amount,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount)||amount<=0||currency is null||currency.Length!=3||!currency.All(char.IsAsciiLetter)||
      input.DueDate<input.IssueDate||input.Description?.Length>500)
    return Results.ValidationProblem(new Dictionary<string,string[]>{{"instrument",["اطلاعات چک، مبلغ، ارز یا تاریخ‌ها معتبر نیست."]}});
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
   if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_MANAGE",ct))return Results.Forbid();
   await using(var partner=new NpgsqlCommand("SELECT 1 FROM business_partners WHERE tenant_id=@t AND company_id=@c AND id=@p AND is_active AND partner_type IN (@kind,'BOTH') FOR KEY SHARE",c,tx)){
    partner.Parameters.AddWithValue("t",tenant);partner.Parameters.AddWithValue("c",companyId);partner.Parameters.AddWithValue("p",input.PartnerId);
    partner.Parameters.AddWithValue("kind",type=="RECEIVED"?"CUSTOMER":"SUPPLIER");if(await partner.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"partnerId",["طرف حساب فعال و متناسب با نوع سند در همین شرکت انتخاب شود."]}});
   }
   var id=Guid.NewGuid();var initial=type=="RECEIVED"?"RECEIVED":"ISSUED";
   try{
    await using var cmd=new NpgsqlCommand("""
     INSERT INTO treasury_instruments(id,tenant_id,company_id,partner_id,instrument_type,instrument_number,bank_name,account_number_masked,issue_date,due_date,amount,currency_code,instrument_status,description,created_by)
     VALUES(@id,@t,@c,@p,@type,@number,@bank,@masked,@issue,@due,@amount,@currency,@status,@description,@actor)
    """,c,tx);
    cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("p",input.PartnerId);
    cmd.Parameters.AddWithValue("type",type!);cmd.Parameters.AddWithValue("number",number!);cmd.Parameters.AddWithValue("bank",bank!);
    Add(cmd,"masked",input.AccountNumberMasked);cmd.Parameters.AddWithValue("issue",input.IssueDate);cmd.Parameters.AddWithValue("due",input.DueDate);
    cmd.Parameters.AddWithValue("amount",amount);cmd.Parameters.AddWithValue("currency",currency!);cmd.Parameters.AddWithValue("status",initial);
    cmd.Parameters.AddWithValue("description",input.Description?.Trim()??"");cmd.Parameters.AddWithValue("actor",actor);await cmd.ExecuteNonQueryAsync(ct);
   }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره این چک در این شرکت و نوع سند قبلاً ثبت شده است."});}
   await Audit(c,tx,tenant,companyId,actor,"TREASURY_INSTRUMENT_CREATED","TREASURY_INSTRUMENT",id,new{type,number,input.PartnerId,dueDate=input.DueDate,amount=amount.ToString(CultureInfo.InvariantCulture),currency},ct);
   await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/treasury/instruments/{id}",new{id,type,number,status=initial});
  });
  treasury.MapPatch("/{instrumentId:guid}/status",async Task<IResult>(Guid companyId,Guid instrumentId,SetInstrumentStatus input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
   var next=Normalize(input.Status);var reason=input.Reason?.Trim();
   if(next is null||!new[]{"DEPOSITED","CLEARED","PAID","BOUNCED","CANCELLED"}.Contains(next))
    return Results.ValidationProblem(new Dictionary<string,string[]>{{"status",["وضعیت مقصد معتبر نیست."]}});
   if((reason?.Length ?? 0)>500||((next is "BOUNCED" or "CANCELLED")&&string.IsNullOrWhiteSpace(reason)))
    return Results.ValidationProblem(new Dictionary<string,string[]>{{"reason",["برای برگشت یا ابطال چک، دلیل حداکثر ۵۰۰ نویسه‌ای الزامی است."]}});
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
   if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_MANAGE",ct))return Results.Forbid();
   await using var cmd=new NpgsqlCommand("UPDATE treasury_instruments SET instrument_status=@status WHERE tenant_id=@t AND company_id=@c AND id=@id RETURNING instrument_type,instrument_number",c,tx);
   cmd.Parameters.AddWithValue("status",next);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",instrumentId);
   try{
    if(next is "BOUNCED" or "CANCELLED")
    {
     await using var reverse=new NpgsqlCommand("""
      INSERT INTO treasury_instrument_invoice_allocation_reversals
       (tenant_id,company_id,allocation_id,amount,reason,created_by)
      SELECT a.tenant_id,a.company_id,a.id,a.amount,@reason,@actor
        FROM treasury_instrument_invoice_allocations a
        LEFT JOIN treasury_instrument_invoice_allocation_reversals r
          ON r.tenant_id=a.tenant_id AND r.company_id=a.company_id AND r.allocation_id=a.id
       WHERE a.tenant_id=@t AND a.company_id=@c AND a.instrument_id=@id AND r.id IS NULL
      """,c,tx);
     reverse.Parameters.AddWithValue("reason",reason!);reverse.Parameters.AddWithValue("actor",actor);
     reverse.Parameters.AddWithValue("t",tenant);reverse.Parameters.AddWithValue("c",companyId);reverse.Parameters.AddWithValue("id",instrumentId);
     await reverse.ExecuteNonQueryAsync(ct);
    }
    await using var r=await cmd.ExecuteReaderAsync(ct);
    if(!await r.ReadAsync(ct))return Results.NotFound();
    var type=r.GetString(0);var number=r.GetString(1);await r.CloseAsync();
    await Audit(c,tx,tenant,companyId,actor,"TREASURY_INSTRUMENT_STATUS_CHANGED","TREASURY_INSTRUMENT",instrumentId,
      new{status=next,reason=reason??""},ct);
    await tx.CommitAsync(ct);return Results.Ok(new{id=instrumentId,type,number,status=next});
   }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.RaiseException){
    return Results.Conflict(new{error="تغییر وضعیت مجاز نیست؛ تخصیص‌های فاکتور باید با دلیل معکوس شوند و گردش وضعیت معتبر باشد."});
   }
  });

  var due=app.MapGroup("/api/companies/{companyId:guid}/treasury/due-dates").RequireAuthorization();
  due.MapGet("/",async Task<IResult>(Guid companyId,DateOnly? fromDate,DateOnly? toDate,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
   if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
   var from=fromDate??DateOnly.FromDateTime(DateTime.UtcNow);var to=toDate??from.AddDays(30);if(to<from)return Results.BadRequest(new{error="بازه تاریخ نامعتبر است."});
   await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
   if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"TREASURY_READ",ct))return Results.Forbid();
   await using var cmd=new NpgsqlCommand("""
    SELECT instrument_type,instrument_status,currency_code,
      count(*)::int,count(*) FILTER(WHERE due_date<CURRENT_DATE)::int,
      coalesce(sum(amount),0)::text
     FROM treasury_instruments WHERE tenant_id=@t AND company_id=@c
      AND due_date BETWEEN @from AND @to AND instrument_status NOT IN ('CLEARED','PAID','CANCELLED')
     GROUP BY instrument_type,instrument_status,currency_code ORDER BY currency_code,instrument_type,instrument_status
    """,c,tx);
   cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("from",from);cmd.Parameters.AddWithValue("to",to);
   var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))
    rows.Add(new{type=r.GetString(0),status=r.GetString(1),currencyCode=r.GetString(2).Trim(),count=r.GetInt32(3),overdueCount=r.GetInt32(4),amount=r.GetString(5)});
   await tx.CommitAsync(ct);return Results.Ok(new{fromDate=from,toDate=to,groups=rows});
  });
 }
 private static string? Normalize(string? s)=>string.IsNullOrWhiteSpace(s)?null:s.Trim().ToUpperInvariant();
 private static void Add(NpgsqlCommand c,string name,string? value)=>c.Parameters.AddWithValue(name,(object?)value?.Trim()??DBNull.Value);
 private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
 private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct){
  await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);
  cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);cmd.Parameters.AddWithValue("type",type);
  cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
 }
}
public sealed record CreateBusinessPartner(string? Code,string? Name,string? Type,string? NationalId,string? EconomicCode,string? Phone,string? Email,string? Address);
public sealed record SetActive(bool IsActive);
public sealed record CreateTreasuryInstrument(string? Type,Guid PartnerId,string? Number,string? BankName,string? AccountNumberMasked,DateOnly IssueDate,DateOnly DueDate,string? Amount,string? CurrencyCode,string? Description);
public sealed record SetInstrumentStatus(string? Status,string? Reason);
