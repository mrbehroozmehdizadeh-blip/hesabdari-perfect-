using System.Security.Claims;
using System.Text.Json;
using Npgsql;

public static class PayrollStatutoryRuleEndpoints
{
 public static void Map(WebApplication app)
 {
  var g=app.MapGroup("/api/companies/{companyId:guid}/payroll").RequireAuthorization();
  g.MapGet("/statutory-rules",ListRules);
  g.MapPost("/statutory-rules",CreateRule);
  g.MapPost("/statutory-rules/{ruleId:guid}/retire",RetireRule);
  g.MapGet("/tax-brackets",ListBrackets);
  g.MapPost("/tax-brackets",CreateBracket);
  g.MapPost("/tax-brackets/{bracketId:guid}/retire",RetireBracket);
 }

 private static bool Identity(ClaimsPrincipal p,out Guid t,out Guid a)
 {
  t=Guid.Empty;a=Guid.Empty;
  return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out t)
   &&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out a);
 }
 private static async Task Tenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("SELECT set_config('app.tenant_id',@t,true)",c,tx);
  q.Parameters.AddWithValue("t",t.ToString());await q.ExecuteNonQueryAsync(ct);
 }
 private static async Task<bool> Permission(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid a,string p,CancellationToken ct)
  =>await AuthorizationQueries.HasPermission(c,tx,t,co,a,p,ct);
 private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid t,Guid co,Guid a,string type,string entity,Guid id,object payload,CancellationToken ct)
 {
  await using var q=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@p::jsonb)",c,tx);
  q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",co);q.Parameters.AddWithValue("a",a);
  q.Parameters.AddWithValue("type",type);q.Parameters.AddWithValue("entity",entity);q.Parameters.AddWithValue("id",id);
  q.Parameters.AddWithValue("p",JsonSerializer.Serialize(payload));await q.ExecuteNonQueryAsync(ct);
 }
 private static string? Jurisdiction(string? value)
 {
  var v=value?.Trim().ToUpperInvariant();
  return string.IsNullOrWhiteSpace(v)||v.Length>12?null:v;
 }

 private static async Task<IResult> ListRules(Guid companyId,string? jurisdictionCode,bool? activeOnly,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  var jurisdiction=string.IsNullOrWhiteSpace(jurisdictionCode)?null:Jurisdiction(jurisdictionCode);
  if(!string.IsNullOrWhiteSpace(jurisdictionCode)&&jurisdiction is null)return Results.BadRequest(new{error="کد حوزه قانونی معتبر نیست."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("""
   SELECT id,jurisdiction_code,rule_code,rule_name,rule_type,calculation_method,
          rate_percent::text,fixed_amount::text,base_floor::text,base_ceiling::text,
          effective_from,effective_to,is_active,created_by,created_at
     FROM payroll_statutory_rules
    WHERE tenant_id=@t AND company_id=@c
      AND (@j IS NULL OR jurisdiction_code=@j)
      AND (NOT @active OR is_active)
    ORDER BY jurisdiction_code,rule_type,rule_code,effective_from DESC
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);
   q.Parameters.AddWithValue("j",(object?)jurisdiction??DBNull.Value);q.Parameters.AddWithValue("active",activeOnly??false);
   await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),jurisdiction=r.GetString(1),code=r.GetString(2),name=r.GetString(3),
    type=r.GetString(4),method=r.GetString(5),ratePercent=r.GetString(6),fixedAmount=r.GetString(7),baseFloor=r.GetString(8),
    baseCeiling=r.IsDBNull(9)?null:r.GetString(9),effectiveFrom=r.GetFieldValue<DateOnly>(10),
    effectiveTo=r.IsDBNull(11)?null:(DateOnly?)r.GetFieldValue<DateOnly>(11),isActive=r.GetBoolean(12),
    createdBy=r.GetGuid(13),createdAt=r.GetDateTime(14)});
  }
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }

 private static async Task<IResult> CreateRule(Guid companyId,CreateStatutoryRuleInput x,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  var jurisdiction=Jurisdiction(x.Jurisdiction);var code=x.Code?.Trim().ToUpperInvariant();var name=x.Name?.Trim();
  var type=x.Type?.Trim().ToUpperInvariant();var method=x.Method?.Trim().ToUpperInvariant();
  if(jurisdiction is null||string.IsNullOrWhiteSpace(code)||code.Length>50||string.IsNullOrWhiteSpace(name)||name.Length>120
    ||type is not("EMPLOYEE_DEDUCTION" or "EMPLOYER_CONTRIBUTION" or "INCOME_TAX" or "OVERTIME_MULTIPLIER")
    ||method is not("PERCENTAGE" or "FIXED" or "BRACKET")
    ||(method=="BRACKET"&&type!="INCOME_TAX")||(type=="OVERTIME_MULTIPLIER"&&method!="PERCENTAGE")
    ||x.RatePercent<0||x.RatePercent>100||x.FixedAmount<0
    ||x.BaseFloor<0||(x.BaseCeiling.HasValue&&x.BaseCeiling.Value<x.BaseFloor)
    ||x.EffectiveFrom==default||(x.EffectiveTo.HasValue&&x.EffectiveTo.Value<x.EffectiveFrom)
    ||(method=="PERCENTAGE"&&x.RatePercent<=0)||(method=="FIXED"&&x.FixedAmount<=0))
   return Results.BadRequest(new{error="نوع قاعده، روش محاسبه، نرخ/مبلغ و بازه اعتبار باید معتبر باشند."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct))return Results.Forbid();
  var id=Guid.NewGuid();
  try
  {
   await using var q=new NpgsqlCommand("""
    INSERT INTO payroll_statutory_rules(id,tenant_id,company_id,jurisdiction_code,rule_code,rule_name,rule_type,
     calculation_method,rate_percent,fixed_amount,base_floor,base_ceiling,effective_from,effective_to,created_by)
    VALUES(@id,@t,@c,@j,@code,@name,@type,@method,@rate,@fixed,@floor,@ceiling,@from,@to,@actor)
    """,c,tx);
   q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);
   q.Parameters.AddWithValue("j",jurisdiction);q.Parameters.AddWithValue("code",code);q.Parameters.AddWithValue("name",name);
   q.Parameters.AddWithValue("type",type);q.Parameters.AddWithValue("method",method);q.Parameters.AddWithValue("rate",x.RatePercent);
   q.Parameters.AddWithValue("fixed",x.FixedAmount);q.Parameters.AddWithValue("floor",x.BaseFloor);
   q.Parameters.AddWithValue("ceiling",(object?)x.BaseCeiling??DBNull.Value);q.Parameters.AddWithValue("from",x.EffectiveFrom);
   q.Parameters.AddWithValue("to",(object?)x.EffectiveTo??DBNull.Value);q.Parameters.AddWithValue("actor",a);
   await q.ExecuteNonQueryAsync(ct);
  }
  catch(PostgresException e)when(e.SqlState==PostgresErrorCodes.UniqueViolation)
  {return Results.Conflict(new{error="نسخه‌ای با همین کد قاعده و تاریخ شروع قبلاً ثبت شده است."});}
  catch(PostgresException e)when(e.SqlState=="P0001")
  {return Results.Conflict(new{error="بازه اعتبار این قاعده با نسخه فعال دیگری هم‌پوشانی دارد یا قاعده با نسخه حقوق قبلی ناسازگار است."});}
  await Audit(c,tx,t,companyId,a,"PAYROLL_STATUTORY_RULE_CREATED","PAYROLL_STATUTORY_RULE",id,new{jurisdiction,code,name,type,method,x.RatePercent,x.FixedAmount,x.BaseFloor,x.BaseCeiling,x.EffectiveFrom,x.EffectiveTo},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/payroll/statutory-rules/{id}",new{id,code,jurisdictionCode=jurisdiction,status="ACTIVE"});
 }

 private static async Task<IResult> RetireRule(Guid companyId,Guid ruleId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct))return Results.Forbid();
  string? code=null;await using(var q=new NpgsqlCommand("UPDATE payroll_statutory_rules SET is_active=false WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active RETURNING rule_code",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",ruleId);code=await q.ExecuteScalarAsync(ct) as string;}
  if(code is null)
  {
   bool exists=false,active=false;
   await using(var q=new NpgsqlCommand("SELECT rule_code,is_active FROM payroll_statutory_rules WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx))
   {
    q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",ruleId);
    await using var r=await q.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct)){exists=true;code=r.GetString(0);active=r.GetBoolean(1);}
   }
   if(!exists)return Results.NotFound();
   if(active)return Results.Conflict(new{error="قاعده به‌دلیل وضعیت فعلی قابل غیرفعال‌سازی نیست."});
   await tx.CommitAsync(ct);return Results.Ok(new{id=ruleId,code,status="INACTIVE",idempotentReplay=true});
  }
  await Audit(c,tx,t,companyId,a,"PAYROLL_STATUTORY_RULE_RETIRED","PAYROLL_STATUTORY_RULE",ruleId,new{code},ct);
  await tx.CommitAsync(ct);return Results.Ok(new{id=ruleId,code,status="INACTIVE"});
 }

 private static async Task<IResult> ListBrackets(Guid companyId,string? jurisdictionCode,bool? activeOnly,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  var jurisdiction=string.IsNullOrWhiteSpace(jurisdictionCode)?null:Jurisdiction(jurisdictionCode);
  if(!string.IsNullOrWhiteSpace(jurisdictionCode)&&jurisdiction is null)return Results.BadRequest(new{error="کد حوزه قانونی معتبر نیست."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_READ",ct))return Results.Forbid();
  var rows=new List<object>();
  await using(var q=new NpgsqlCommand("""
   SELECT id,jurisdiction_code,lower_bound::text,upper_bound::text,rate_percent::text,fixed_offset::text,
          effective_from,effective_to,is_active,created_by,created_at
     FROM payroll_tax_brackets
    WHERE tenant_id=@t AND company_id=@c AND (@j IS NULL OR jurisdiction_code=@j)
      AND (NOT @active OR is_active)
    ORDER BY jurisdiction_code,effective_from DESC,lower_bound
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);
   q.Parameters.AddWithValue("j",(object?)jurisdiction??DBNull.Value);q.Parameters.AddWithValue("active",activeOnly??false);
   await using var r=await q.ExecuteReaderAsync(ct);
   while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),jurisdiction=r.GetString(1),lowerBound=r.GetString(2),
    upperBound=r.IsDBNull(3)?null:r.GetString(3),ratePercent=r.GetString(4),fixedOffset=r.GetString(5),
    effectiveFrom=r.GetFieldValue<DateOnly>(6),effectiveTo=r.IsDBNull(7)?null:(DateOnly?)r.GetFieldValue<DateOnly>(7),
    isActive=r.GetBoolean(8),createdBy=r.GetGuid(9),createdAt=r.GetDateTime(10)});
  }
  await tx.CommitAsync(ct);return Results.Ok(rows);
 }

 private static async Task<IResult> CreateBracket(Guid companyId,CreateTaxBracketInput x,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  var jurisdiction=Jurisdiction(x.Jurisdiction);
  if(jurisdiction is null||x.LowerBound<0||(x.UpperBound.HasValue&&x.UpperBound.Value<=x.LowerBound)
    ||x.RatePercent<0||x.RatePercent>100||x.FixedOffset<0||x.EffectiveFrom==default
    ||(x.EffectiveTo.HasValue&&x.EffectiveTo.Value<x.EffectiveFrom))
   return Results.BadRequest(new{error="حدود مبلغ، نرخ، تعدیل و بازه اعتبار طبقه مالیاتی معتبر نیست."});
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct))return Results.Forbid();
  await using(var q=new NpgsqlCommand("""
   SELECT 1 FROM payroll_statutory_rules
    WHERE tenant_id=@t AND company_id=@c AND jurisdiction_code=@j AND rule_type='INCOME_TAX'
      AND calculation_method='BRACKET' AND is_active AND effective_from<=@from
      AND (effective_to IS NULL OR (@to IS NOT NULL AND effective_to>=@to))
    LIMIT 1
   """,c,tx))
  {
   q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("j",jurisdiction);
   q.Parameters.AddWithValue("from",x.EffectiveFrom);q.Parameters.AddWithValue("to",(object?)x.EffectiveTo??DBNull.Value);
   if(await q.ExecuteScalarAsync(ct)is null)return Results.Conflict(new{error="ابتدا باید قاعده فعال مالیات پلکانی با بازه اعتبار پوشاننده طبقه تعریف شود."});
  }
  var id=Guid.NewGuid();
  try
  {
   await using var q=new NpgsqlCommand("""
    INSERT INTO payroll_tax_brackets(id,tenant_id,company_id,jurisdiction_code,lower_bound,upper_bound,rate_percent,
     fixed_offset,effective_from,effective_to,created_by)
    VALUES(@id,@t,@c,@j,@lower,@upper,@rate,@offset,@from,@to,@actor)
    """,c,tx);
   q.Parameters.AddWithValue("id",id);q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);
   q.Parameters.AddWithValue("j",jurisdiction);q.Parameters.AddWithValue("lower",x.LowerBound);
   q.Parameters.AddWithValue("upper",(object?)x.UpperBound??DBNull.Value);q.Parameters.AddWithValue("rate",x.RatePercent);
   q.Parameters.AddWithValue("offset",x.FixedOffset);q.Parameters.AddWithValue("from",x.EffectiveFrom);
   q.Parameters.AddWithValue("to",(object?)x.EffectiveTo??DBNull.Value);q.Parameters.AddWithValue("actor",a);
   await q.ExecuteNonQueryAsync(ct);
  }
  catch(PostgresException e)when(e.SqlState=="P0001")
  {return Results.Conflict(new{error="طبقه مالیاتی با طبقه دیگری در بازه مبلغ و تاریخ هم‌پوشانی دارد."});}
  await Audit(c,tx,t,companyId,a,"PAYROLL_TAX_BRACKET_CREATED","PAYROLL_TAX_BRACKET",id,new{jurisdiction,x.LowerBound,x.UpperBound,x.RatePercent,x.FixedOffset,x.EffectiveFrom,x.EffectiveTo},ct);
  await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/payroll/tax-brackets/{id}",new{id,jurisdictionCode=jurisdiction,status="ACTIVE"});
 }

 private static async Task<IResult> RetireBracket(Guid companyId,Guid bracketId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)
 {
  if(!Identity(user,out var t,out var a)||ds is null)return Results.Unauthorized();
  await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await Tenant(c,tx,t,ct);
  if(!await Permission(c,tx,t,companyId,a,"PAYROLL_MANAGE",ct))return Results.Forbid();
  string? jurisdiction=null;await using(var q=new NpgsqlCommand("UPDATE payroll_tax_brackets SET is_active=false WHERE tenant_id=@t AND company_id=@c AND id=@id AND is_active RETURNING jurisdiction_code",c,tx))
  {q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",bracketId);jurisdiction=await q.ExecuteScalarAsync(ct) as string;}
  if(jurisdiction is null)
  {
   bool exists=false,active=false;
   await using(var q=new NpgsqlCommand("SELECT jurisdiction_code,is_active FROM payroll_tax_brackets WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx))
   {
    q.Parameters.AddWithValue("t",t);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",bracketId);
    await using var r=await q.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct)){exists=true;jurisdiction=r.GetString(0);active=r.GetBoolean(1);}
   }
   if(!exists)return Results.NotFound();
   if(active)return Results.Conflict(new{error="طبقه مالیاتی به‌دلیل وضعیت فعلی قابل غیرفعال‌سازی نیست."});
   await tx.CommitAsync(ct);return Results.Ok(new{id=bracketId,jurisdictionCode=jurisdiction,status="INACTIVE",idempotentReplay=true});
  }
  await Audit(c,tx,t,companyId,a,"PAYROLL_TAX_BRACKET_RETIRED","PAYROLL_TAX_BRACKET",bracketId,new{jurisdictionCode=jurisdiction},ct);
  await tx.CommitAsync(ct);return Results.Ok(new{id=bracketId,jurisdictionCode=jurisdiction,status="INACTIVE"});
 }
}

public sealed record CreateStatutoryRuleInput(string? Jurisdiction,string? Code,string? Name,string? Type,string? Method,
 decimal RatePercent,decimal FixedAmount,decimal BaseFloor,decimal? BaseCeiling,DateOnly EffectiveFrom,DateOnly? EffectiveTo);
public sealed record CreateTaxBracketInput(string? Jurisdiction,decimal LowerBound,decimal? UpperBound,decimal RatePercent,
 decimal FixedOffset,DateOnly EffectiveFrom,DateOnly? EffectiveTo);
