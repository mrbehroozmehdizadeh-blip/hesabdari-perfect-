using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace Samaneh.Api.IntegrationTests;

public sealed class CheckRegisterPostgresIntegrationTests : IAsyncLifetime
{
    private const string SigningKey = "samaneh-check-register-integration-signing-key-32-bytes";
    private const string Issuer = "samaneh-check-register-tests";
    private const string Audience = "samaneh-check-register-api";
    private readonly string? _connectionString = Environment.GetEnvironmentVariable("SAMANEH_ACCOUNT_TEST_CONNECTION");
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _companyId = Guid.NewGuid();
    private readonly Guid _actorId = Guid.NewGuid();
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString)) return;
        await using var ds = NpgsqlDataSource.Create(_connectionString);
        await using var c = await ds.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await using (var tenant = new NpgsqlCommand("""
            INSERT INTO tenants(id,tenant_code,display_name) VALUES(@id,@code,'Check register integration')
            """, c, tx))
        {
            tenant.Parameters.AddWithValue("id", _tenantId);
            tenant.Parameters.AddWithValue("code", "CHK-" + _tenantId.ToString("N"));
            await tenant.ExecuteNonQueryAsync();
        }
        await using (var company = new NpgsqlCommand("""
            INSERT INTO companies(id,tenant_id,company_code,legal_name,functional_currency)
            VALUES(@company,@tenant,'MAIN','Check register integration','IRR')
            """, c, tx))
        {
            company.Parameters.AddWithValue("company", _companyId);
            company.Parameters.AddWithValue("tenant", _tenantId);
            await company.ExecuteNonQueryAsync();
        }
        await using (var membership = new NpgsqlCommand("""
            INSERT INTO company_memberships(tenant_id,company_id,user_id,role_code,is_active)
            VALUES(@tenant,@company,@actor,'FINANCE_ADMIN',true)
            """, c, tx))
        {
            membership.Parameters.AddWithValue("tenant", _tenantId);
            membership.Parameters.AddWithValue("company", _companyId);
            membership.Parameters.AddWithValue("actor", _actorId);
            await membership.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", _connectionString);
            builder.UseSetting("Authentication:SigningKey", SigningKey);
            builder.UseSetting("Authentication:Issuer", Issuer);
            builder.UseSetting("Authentication:Audience", Audience);
        });
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
    }

    [Fact]
    public async Task CheckApi_CreatesTracksAndRejectsInvalidLifecycleTransitions()
    {
        if (_client is null) return;
        var route = $"/api/companies/{_companyId}/checks/";
        var number = "CHK-" + Guid.NewGuid().ToString("N")[..12];
        Guid id;
        using (var create = await _client.PostAsJsonAsync(route, new {
            direction = "RECEIVED", instrumentNumber = number, counterpartyName = "طرف آزمایشی",
            bankName = "بانک آزمایشی", bankAccountId = (Guid?)null,
            issueDate = new DateOnly(2026, 12, 1), dueDate = new DateOnly(2026, 12, 20),
            amount = 1250000.125m, currencyCode = "IRR", description = "آزمون گردش چک"
        }))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var payload = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            id = payload.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("RECEIVED", payload.RootElement.GetProperty("status").GetString());
        }

        using (var list = await _client.GetAsync(route + "?direction=RECEIVED&asOf=2026-12-15"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var payload = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Contains(payload.RootElement.GetProperty("items").EnumerateArray(),
                row => row.GetProperty("id").GetGuid() == id);
            Assert.Equal(1, payload.RootElement.GetProperty("summary").GetProperty("dueNextSevenDays").GetInt64());
        }

        using (var deposited = await _client.PatchAsJsonAsync(route + id + "/status", new { status = "DEPOSITED", note = "واگذاری" }))
            Assert.Equal(HttpStatusCode.OK, deposited.StatusCode);
        using (var cleared = await _client.PatchAsJsonAsync(route + id + "/status", new { status = "CLEARED", note = "وصول" }))
            Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        using (var invalid = await _client.PatchAsJsonAsync(route + id + "/status", new { status = "BOUNCED", note = "نباید مجاز باشد" }))
            Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);

        using (var history = await _client.GetAsync(route + id + "/history"))
        {
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            var rows = await history.Content.ReadFromJsonAsync<JsonElement[]>();
            Assert.NotNull(rows);
            Assert.Equal(3, rows.Length);
        }

        using var foreignClient = _factory!.CreateClient();
        foreignClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(Guid.NewGuid(), Guid.NewGuid()));
        using var foreignRead = await foreignClient.GetAsync(route);
        Assert.Equal(HttpStatusCode.Forbidden, foreignRead.StatusCode);
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
        if (string.IsNullOrWhiteSpace(_connectionString)) return;
        await using var ds = NpgsqlDataSource.Create(_connectionString);
        await using var c = await ds.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        foreach (var sql in new[] {
            "DELETE FROM financial_instrument_status_history WHERE tenant_id=@tenant",
            "DELETE FROM financial_instruments WHERE tenant_id=@tenant",
            "DELETE FROM audit_events WHERE tenant_id=@tenant",
            "DELETE FROM company_memberships WHERE tenant_id=@tenant",
            "DELETE FROM companies WHERE tenant_id=@tenant",
            "DELETE FROM tenants WHERE id=@tenant"
        })
        {
            await using var cmd = new NpgsqlCommand(sql, c, tx);
            cmd.Parameters.AddWithValue("tenant", _tenantId);
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    private string CreateToken(Guid? tenantId = null, Guid? actorId = null)
    {
        static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');
        var header = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { alg="HS256", typ="JWT" })));
        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
            iss=Issuer, aud=Audience, exp=DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds(),
            tenant_id=tenantId ?? _tenantId, sub=actorId ?? _actorId
        })));
        var unsigned = header + "." + payload;
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(SigningKey));
        return unsigned + "." + Encode(hmac.ComputeHash(Encoding.UTF8.GetBytes(unsigned)));
    }
}
