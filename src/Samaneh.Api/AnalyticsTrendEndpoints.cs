using System.Security.Claims;
using Npgsql;

public static class AnalyticsTrendEndpoints
{
    public static void Map(WebApplication app)
    {
        var group=app.MapGroup("/api/companies/{companyId:guid}/analytics/trends").RequireAuthorization();
        group.MapGet("/general-ledger",async Task<IResult>(Guid companyId,DateOnly fromDate,DateOnly toDate,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            if(toDate<fromDate||toDate.DayNumber-fromDate.DayNumber>366*3)
                return Results.ValidationProblem(new Dictionary<string,string[]>{{"dateRange",["بازه تحلیل باید معتبر و حداکثر سه سال باشد."]}});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
            await using(var context=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx)){
                context.Parameters.AddWithValue("tenant",tenant.ToString());await context.ExecuteNonQueryAsync(ct);
            }
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"REPORT_RUN",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                WITH monthly AS(
                  SELECT date_trunc('month',gl.entry_date)::date AS period_start,
                         COALESCE(sum(gl.debit_amount),0)::numeric(28,8) AS debit,
                         COALESCE(sum(gl.credit_amount),0)::numeric(28,8) AS credit
                    FROM general_ledger_lines gl
                   WHERE gl.tenant_id=@t AND gl.company_id=@c
                     AND gl.entry_date>=@fromDate AND gl.entry_date<=@toDate
                   GROUP BY date_trunc('month',gl.entry_date)::date
                ), trend AS(
                  SELECT period_start,debit,credit,debit-credit AS net,
                         lag(debit) OVER(ORDER BY period_start) AS previous_debit,
                         lag(credit) OVER(ORDER BY period_start) AS previous_credit
                    FROM monthly
                )
                SELECT period_start,debit,credit,net,
                       CASE WHEN previous_debit IS NULL OR previous_debit=0 THEN NULL
                            ELSE round((debit-previous_debit)/abs(previous_debit)*100,2) END AS debit_change_percent,
                       CASE WHEN previous_credit IS NULL OR previous_credit=0 THEN NULL
                            ELSE round((credit-previous_credit)/abs(previous_credit)*100,2) END AS credit_change_percent
                  FROM trend ORDER BY period_start
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            cmd.Parameters.AddWithValue("fromDate",fromDate);cmd.Parameters.AddWithValue("toDate",toDate);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{periodStart=r.GetDateTime(0),debit=r.GetDecimal(1),credit=r.GetDecimal(2),net=r.GetDecimal(3),
                    debitChangePercent=r.IsDBNull(4)?(decimal?)null:r.GetDecimal(4),creditChangePercent=r.IsDBNull(5)?(decimal?)null:r.GetDecimal(5)});
            await tx.CommitAsync(ct);return Results.Ok(new{fromDate,toDate,periodCount=rows.Count,rows});
        });
    }
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
}
