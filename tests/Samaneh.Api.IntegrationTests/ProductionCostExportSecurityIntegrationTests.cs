using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Samaneh.Api.IntegrationTests;

public sealed class ProductionCostExportSecurityIntegrationTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public ProductionCostExportSecurityIntegrationTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:SigningKey", "integration-test-signing-key-at-least-32-bytes");
            builder.UseSetting("Authentication:Issuer", "samaneh-integration-tests");
            builder.UseSetting("Authentication:Audience", "samaneh-api");
            builder.UseSetting("ConnectionStrings:Postgres", "");
        });
    }

    [Theory]
    [InlineData("export.csv")]
    [InlineData("export.xlsx")]
    public async Task ProductionCostExports_RejectAnonymousRequests(string export)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(ExportPath(export));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("export.csv")]
    [InlineData("export.xlsx")]
    public async Task ProductionCostExports_RejectTokenWithoutTenantClaim(string export)
    {
        using var client = CreateAuthenticatedClient(tenantId: null, subject: Guid.NewGuid().ToString());
        using var response = await client.GetAsync(ExportPath(export));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("export.csv")]
    [InlineData("export.xlsx")]
    public async Task ProductionCostExports_RejectTokenWithoutSubjectClaim(string export)
    {
        using var client = CreateAuthenticatedClient(tenantId: Guid.NewGuid().ToString(), subject: null);
        using var response = await client.GetAsync(ExportPath(export));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("export.csv")]
    [InlineData("export.xlsx")]
    public async Task ProductionCostExports_DoNotReturnReportWhenDatabaseIsUnavailable(string export)
    {
        using var client = CreateAuthenticatedClient(
            tenantId: Guid.NewGuid().ToString(),
            subject: Guid.NewGuid().ToString());
        using var response = await client.GetAsync(ExportPath(export));

        // The test host intentionally has no usable database. The endpoint must fail
        // closed and must not return a successful report response.
        Assert.False(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task AnalyticsReportRunCancellation_RejectsAnonymousRequests()
    {
        using var client = _factory.CreateClient();
        using var response = await client.PostAsync(
            $"/api/companies/{Guid.NewGuid()}/analytics/reports/runs/{Guid.NewGuid()}/cancel",
            content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AnalyticsReportRunCancellation_RejectsTokenWithoutTenantClaim()
    {
        using var client = CreateAuthenticatedClient(tenantId: null, subject: Guid.NewGuid().ToString());
        using var response = await client.PostAsync(
            $"/api/companies/{Guid.NewGuid()}/analytics/reports/runs/{Guid.NewGuid()}/cancel",
            content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string ExportPath(string export) =>
        $"/api/companies/{Guid.NewGuid()}/production/orders/{Guid.NewGuid()}/cost-analysis/{export}";

    private HttpClient CreateAuthenticatedClient(string? tenantId, string? subject)
    {
        var client = _factory.CreateClient();
        var header = Base64Url(JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" }));
        var payload = Base64Url(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["iss"] = "samaneh-integration-tests",
            ["aud"] = "samaneh-api",
            ["exp"] = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(),
            ["tenant_id"] = tenantId,
            ["sub"] = subject
        }));
        var unsigned = $"{header}.{payload}";
        var key = Encoding.UTF8.GetBytes("integration-test-signing-key-at-least-32-bytes");
        var signature = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(unsigned));
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", $"{unsigned}.{Base64Url(signature)}");
        return client;
    }

    private static string Base64Url(string value) => Base64Url(Encoding.UTF8.GetBytes(value));

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
