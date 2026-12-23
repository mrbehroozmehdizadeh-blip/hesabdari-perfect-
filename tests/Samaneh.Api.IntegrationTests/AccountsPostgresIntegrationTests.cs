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

/// <summary>
/// Exercises the real account API against a migrated PostgreSQL database.
/// The test is activated by SAMANEH_ACCOUNT_TEST_CONNECTION in CI.
/// </summary>
public sealed class AccountsPostgresIntegrationTests : IAsyncLifetime
{
    private const string SigningKey = "samaneh-postgres-integration-signing-key-32-bytes";
    private const string Issuer = "samaneh-account-integration-tests";
    private const string Audience = "samaneh-account-api";
    private readonly string? _connectionString = Environment.GetEnvironmentVariable("SAMANEH_ACCOUNT_TEST_CONNECTION");
    private readonly string? _runtimeConnectionString = Environment.GetEnvironmentVariable("SAMANEH_ACCOUNT_TEST_RUNTIME_CONNECTION");
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _companyId = Guid.NewGuid();
    private readonly Guid _actorId = Guid.NewGuid();
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString))
            return;

        await using var dataSource = NpgsqlDataSource.Create(_connectionString);
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using (var tenant = new NpgsqlCommand("""
            INSERT INTO tenants(id, tenant_code, display_name)
            VALUES (@tenant, @code, 'Account API integration test')
            """, connection, transaction))
        {
            tenant.Parameters.AddWithValue("tenant", _tenantId);
            tenant.Parameters.AddWithValue("code", "ACCT-" + _tenantId.ToString("N"));
            await tenant.ExecuteNonQueryAsync();
        }
        await using (var company = new NpgsqlCommand("""
            INSERT INTO companies(id, tenant_id, company_code, legal_name, functional_currency)
            VALUES (@company, @tenant, 'MAIN', 'Account API integration test', 'IRR')
            """, connection, transaction))
        {
            company.Parameters.AddWithValue("tenant", _tenantId);
            company.Parameters.AddWithValue("company", _companyId);
            await company.ExecuteNonQueryAsync();
        }
        await using (var membership = new NpgsqlCommand("""
            INSERT INTO company_memberships(tenant_id, company_id, user_id, role_code, is_active)
            VALUES (@tenant, @company, @actor, 'FINANCE_ADMIN', true)
            """, connection, transaction))
        {
            membership.Parameters.AddWithValue("tenant", _tenantId);
            membership.Parameters.AddWithValue("company", _companyId);
            membership.Parameters.AddWithValue("actor", _actorId);
            await membership.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", _runtimeConnectionString ?? _connectionString);
            builder.UseSetting("Authentication:SigningKey", SigningKey);
            builder.UseSetting("Authentication:Issuer", Issuer);
            builder.UseSetting("Authentication:Audience", Audience);
        });
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
    }

    [Fact]
    public async Task AccountApi_RejectsIdentityWithoutTenantOrSubjectClaims()
    {
        if (_factory is null)
            return;

        foreach (var token in new[]
        {
            CreateTokenWithClaims(includeTenant: false, includeSubject: true),
            CreateTokenWithClaims(includeTenant: true, includeSubject: false)
        })
        {
            using var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.GetAsync($"/api/companies/{_companyId}/accounts/");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task AccountApi_RejectsExpiredAccessToken()
    {
        if (_factory is null)
            return;

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", CreateTokenWithClaims(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-5)));

        using var response = await client.GetAsync($"/api/companies/{_companyId}/accounts/");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AccountApi_InactiveMembershipCannotReadCompanyData()
    {
        if (_factory is null || string.IsNullOrWhiteSpace(_connectionString))
            return;

        var inactiveUserId = Guid.NewGuid();
        await using (var dataSource = NpgsqlDataSource.Create(_connectionString))
        await using (var connection = await dataSource.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand("""
            INSERT INTO company_memberships(tenant_id, company_id, user_id, role_code, is_active)
            VALUES (@tenant, @company, @actor, 'FINANCE_ADMIN', false)
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", _tenantId);
            command.Parameters.AddWithValue("company", _companyId);
            command.Parameters.AddWithValue("actor", inactiveUserId);
            await command.ExecuteNonQueryAsync();
        }

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", CreateToken(_tenantId, inactiveUserId));

        using var response = await client.GetAsync($"/api/companies/{_companyId}/accounts/");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AccountApi_DoesNotExposeCompanyToAnotherTenant()
    {
        if (_factory is null)
            return;

        // A validly signed identity from another tenant must not inherit access
        // merely by knowing the target company's GUID.
        using var foreignClient = _factory.CreateClient();
        foreignClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(Guid.NewGuid(), Guid.NewGuid()));

        using var response = await foreignClient.GetAsync($"/api/companies/{_companyId}/accounts/");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AccountApi_ReadOnlyRoleCanReadButCannotMutate()
    {
        if (_factory is null || string.IsNullOrWhiteSpace(_connectionString))
            return;

        var readerId = Guid.NewGuid();
        await using (var dataSource = NpgsqlDataSource.Create(_connectionString))
        await using (var connection = await dataSource.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand("""
            INSERT INTO company_memberships(tenant_id, company_id, user_id, role_code, is_active)
            VALUES (@tenant, @company, @actor, 'FINANCE_VIEWER', true)
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", _tenantId);
            command.Parameters.AddWithValue("company", _companyId);
            command.Parameters.AddWithValue("actor", readerId);
            await command.ExecuteNonQueryAsync();
        }

        using var readerClient = _factory.CreateClient();
        readerClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(_tenantId, readerId));

        var route = $"/api/companies/{_companyId}/accounts/";
        using (var read = await readerClient.GetAsync(route))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        using var write = await readerClient.PostAsJsonAsync(route, new
        {
            code = "VIEWER-001", name = "نباید ثبت شود", level = 1, parentId = (Guid?)null,
            accountClass = "ASSET", normalBalance = "DEBIT", detailMode = "NONE", isPostable = false
        });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task CashFlowForecast_ReturnsStructuredNetScheduleForNewCompany()
    {
        if (_client is null)
            return;

        var asOf = DateOnly.FromDateTime(DateTime.UtcNow);
        using var response = await _client.GetAsync(
            $"/api/companies/{_companyId}/cash-flow-forecast?asOf={asOf:yyyy-MM-dd}&horizonDays=30");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        Assert.Equal("INSTRUMENT_STATUS_CURRENT_AT_QUERY_TIME", root.GetProperty("statusBasis").GetString());
        Assert.Empty(root.GetProperty("actualBankBalances").EnumerateArray());
        Assert.Empty(root.GetProperty("invoiceExposure").EnumerateArray());
        Assert.Empty(root.GetProperty("treasuryInstrumentExposure").EnumerateArray());
        Assert.Empty(root.GetProperty("netCashForecast").EnumerateArray());
        Assert.Empty(root.GetProperty("projectedCashPosition").EnumerateArray());
    }

    [Fact]
    public async Task AccountApi_SupportsReadCreateUpdateAndGuardedDeleteAgainstPostgres()
    {
        if (_client is null)
            return; // Local runs without the dedicated PostgreSQL test database remain lightweight.

        var route = $"/api/companies/{_companyId}/accounts/";
        using (var initial = await _client.GetAsync(route))
        {
            Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
            var rows = await initial.Content.ReadFromJsonAsync<JsonElement[]>();
            Assert.NotNull(rows);
            Assert.Empty(rows);
        }

        Guid rootId;
        using (var root = await _client.PostAsJsonAsync(route, new
        {
            code = "100", name = "دارایی‌ها", level = 1, parentId = (Guid?)null,
            accountClass = "ASSET", normalBalance = "DEBIT", detailMode = "NONE", isPostable = false
        }))
        {
            Assert.Equal(HttpStatusCode.Created, root.StatusCode);
            using var payload = JsonDocument.Parse(await root.Content.ReadAsStringAsync());
            rootId = payload.RootElement.GetProperty("id").GetGuid();
        }

        Guid childId;
        using (var child = await _client.PostAsJsonAsync(route, new
        {
            code = "101", name = "صندوق", level = 2, parentId = rootId,
            accountClass = "ASSET", normalBalance = "DEBIT", detailMode = "FIXED", isPostable = true
        }))
        {
            Assert.Equal(HttpStatusCode.Created, child.StatusCode);
            using var payload = JsonDocument.Parse(await child.Content.ReadAsStringAsync());
            childId = payload.RootElement.GetProperty("id").GetGuid();
        }

        var fixedDetailsRoute = route + childId + "/fixed-details/";
        Guid fixedDetailId;
        using (var fixedDetail = await _client.PostAsJsonAsync(fixedDetailsRoute, new { code = "BR-001", name = "شعبه مرکزی" }))
        {
            Assert.Equal(HttpStatusCode.Created, fixedDetail.StatusCode);
            using var payload = JsonDocument.Parse(await fixedDetail.Content.ReadAsStringAsync());
            fixedDetailId = payload.RootElement.GetProperty("id").GetGuid();
        }

        using (var fixedDetailList = await _client.GetAsync(fixedDetailsRoute))
        {
            Assert.Equal(HttpStatusCode.OK, fixedDetailList.StatusCode);
            var rows = await fixedDetailList.Content.ReadFromJsonAsync<JsonElement[]>();
            Assert.NotNull(rows);
            Assert.Single(rows);
        }

        using (var duplicateFixedDetail = await _client.PostAsJsonAsync(fixedDetailsRoute, new { code = "BR-001", name = "کد تکراری" }))
            Assert.Equal(HttpStatusCode.Conflict, duplicateFixedDetail.StatusCode);

        using (var deactivateFixedDetail = await _client.PatchAsJsonAsync(fixedDetailsRoute + fixedDetailId + "/active", new { isActive = false }))
            Assert.Equal(HttpStatusCode.OK, deactivateFixedDetail.StatusCode);

        using (var deleteUnusedFixedDetail = await _client.DeleteAsync(fixedDetailsRoute + fixedDetailId))
            Assert.Equal(HttpStatusCode.NoContent, deleteUnusedFixedDetail.StatusCode);

        using (var duplicate = await _client.PostAsJsonAsync(route, new
        {
            code = "100", name = "کد تکراری", level = 1, parentId = (Guid?)null,
            accountClass = "ASSET", normalBalance = "DEBIT", detailMode = "NONE", isPostable = false
        }))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using (var update = await _client.PutAsJsonAsync(route + childId, new { name = "صندوق اصلی", isActive = false }))
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        using (var blockedDelete = await _client.DeleteAsync(route + rootId))
            Assert.Equal(HttpStatusCode.Conflict, blockedDelete.StatusCode);

        using (var deleteChild = await _client.DeleteAsync(route + childId))
            Assert.Equal(HttpStatusCode.NoContent, deleteChild.StatusCode);

        using (var deleteRoot = await _client.DeleteAsync(route + rootId))
            Assert.Equal(HttpStatusCode.NoContent, deleteRoot.StatusCode);

        using (var final = await _client.GetAsync(route))
        {
            Assert.Equal(HttpStatusCode.OK, final.StatusCode);
            var rows = await final.Content.ReadFromJsonAsync<JsonElement[]>();
            Assert.NotNull(rows);
            Assert.Empty(rows);
        }
    }


    [Fact]
    public async Task MembershipInvitation_RequiresVerifiedMatchingEmailAndCanOnlyBeAcceptedOnce()
    {
        if (_factory is null || _client is null || string.IsNullOrWhiteSpace(_connectionString))
            return;

        const string invitedEmail = "New.User@example.com";
        using var created = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/memberships/invitations",
            new { email = invitedEmail, roleCode = "FINANCE_VIEWER" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var invitationId = createdBody.RootElement.GetProperty("id").GetGuid();
        var token = createdBody.RootElement.GetProperty("token").GetString();
        Assert.NotNull(token);
        Assert.Equal(64, token.Length);

        using (var list = await _client.GetAsync($"/api/companies/{_companyId}/memberships/invitations"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var body = await list.Content.ReadAsStringAsync();
            Assert.Contains(invitationId.ToString(), body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(token, body, StringComparison.Ordinal);
        }

        using (var wrongEmailClient = _factory.CreateClient())
        {
            wrongEmailClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", CreateTokenWithEmail("someone-else@example.com", Guid.NewGuid()));
            using var wrongEmail = await wrongEmailClient.PostAsJsonAsync(
                "/api/membership-invitations/accept", new { token });
            Assert.Equal(HttpStatusCode.Forbidden, wrongEmail.StatusCode);
        }

        var invitedUserId = Guid.NewGuid();
        using (var invitedClient = _factory.CreateClient())
        {
            invitedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", CreateTokenWithEmail(invitedEmail, invitedUserId));
            using var accepted = await invitedClient.PostAsJsonAsync(
                "/api/membership-invitations/accept", new { token });
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

            using var replay = await invitedClient.PostAsJsonAsync(
                "/api/membership-invitations/accept", new { token });
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        }

        await using var dataSource = NpgsqlDataSource.Create(_connectionString);
        await using var connection = await dataSource.OpenConnectionAsync();
        await using (var membership = new NpgsqlCommand("""
            SELECT role_code FROM company_memberships
             WHERE tenant_id=@tenant AND company_id=@company AND user_id=@user AND is_active=true
            """, connection))
        {
            membership.Parameters.AddWithValue("tenant", _tenantId);
            membership.Parameters.AddWithValue("company", _companyId);
            membership.Parameters.AddWithValue("user", invitedUserId);
            Assert.Equal("FINANCE_VIEWER", await membership.ExecuteScalarAsync());
        }

        await using (var stored = new NpgsqlCommand("""
            SELECT token_hash, accepted_at, accepted_by FROM company_invitations
             WHERE tenant_id=@tenant AND id=@id
            """, connection))
        {
            stored.Parameters.AddWithValue("tenant", _tenantId);
            stored.Parameters.AddWithValue("id", invitationId);
            await using var reader = await stored.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            var storedDigest = (byte[])reader["token_hash"];
            Assert.Equal(SHA256.HashData(Encoding.ASCII.GetBytes(token!)), storedDigest);
            Assert.False(reader.IsDBNull(1));
            Assert.Equal(invitedUserId, reader.GetGuid(2));
        }
    }

    [Fact]
    public async Task MembershipInvitation_CreatorCanRevokeAndRevokedTokenCannotBeAccepted()
    {
        if (_factory is null || _client is null)
            return;

        using var created = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/memberships/invitations",
            new { email = "revoke-me@example.com", roleCode = "FINANCE_VIEWER" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var invitationId = body.RootElement.GetProperty("id").GetGuid();
        var token = body.RootElement.GetProperty("token").GetString();

        using (var revoked = await _client.PostAsync(
            $"/api/companies/{_companyId}/memberships/invitations/{invitationId}/revoke", null))
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        using var invitedClient = _factory.CreateClient();
        invitedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", CreateTokenWithEmail("revoke-me@example.com", Guid.NewGuid()));
        using var accepted = await invitedClient.PostAsJsonAsync(
            "/api/membership-invitations/accept", new { token });
        Assert.Equal(HttpStatusCode.Unauthorized, accepted.StatusCode);
    }

    [Fact]
    public async Task BouncedChequeReversalRestoresInvoiceBalanceAndBlocksReversedSettlementPosting()
    {
        if (_client is null)
            return;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var suffix = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        Guid partnerId;
        using (var partner = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/partners/",
            new { code = "REV-" + suffix, name = "Reversal integration customer", type = "CUSTOMER" }))
        {
            Assert.Equal(HttpStatusCode.Created, partner.StatusCode);
            using var body = JsonDocument.Parse(await partner.Content.ReadAsStringAsync());
            partnerId = body.RootElement.GetProperty("id").GetGuid();
        }

        Guid invoiceId;
        using (var invoice = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/invoices/",
            new
            {
                type = "SALE", partnerId, number = "REV-" + suffix,
                invoiceDate = today, dueDate = today.AddDays(10), currencyCode = "IRR",
                description = "Cheque reversal integration test",
                lines = new[] { new { description = "Test service", quantity = "1", unitPrice = "1000", discountAmount = "0", taxRate = "0" } }
            }))
        {
            Assert.Equal(HttpStatusCode.Created, invoice.StatusCode);
            using var body = JsonDocument.Parse(await invoice.Content.ReadAsStringAsync());
            invoiceId = body.RootElement.GetProperty("id").GetGuid();
        }

        Guid instrumentId;
        using (var instrument = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/treasury/instruments/",
            new
            {
                type = "RECEIVED", partnerId, number = "CHQ-" + suffix, bankName = "Integration Bank",
                accountNumberMasked = "****1234", issueDate = today, dueDate = today.AddDays(5),
                amount = "400", currencyCode = "IRR", description = "Cheque reversal test"
            }))
        {
            Assert.Equal(HttpStatusCode.Created, instrument.StatusCode);
            using var body = JsonDocument.Parse(await instrument.Content.ReadAsStringAsync());
            instrumentId = body.RootElement.GetProperty("id").GetGuid();
        }

        using var allocation = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/invoices/{invoiceId}/instrument-allocations",
            new { instrumentId, settlementDate = today, amount = "400", reference = "CHQ-" + suffix, description = "Allocated cheque" });
        Assert.Equal(HttpStatusCode.Created, allocation.StatusCode);
        using var allocationBody = JsonDocument.Parse(await allocation.Content.ReadAsStringAsync());
        var settlementId = allocationBody.RootElement.GetProperty("settlementId").GetGuid();

        async Task<decimal> ReadOutstanding()
        {
            using var response = await _client.GetAsync($"/api/companies/{_companyId}/invoices/");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var rows = await response.Content.ReadFromJsonAsync<JsonElement[]>();
            var row = Assert.Single(rows!, x => x.GetProperty("id").GetGuid() == invoiceId);
            return decimal.Parse(row.GetProperty("outstandingAmount").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        }

        async Task<decimal> ReadAgingOutstanding()
        {
            using var response = await _client.GetAsync(
                $"/api/companies/{_companyId}/invoices/aging?asOf={today:yyyy-MM-dd}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var groups = body.RootElement.GetProperty("groups").EnumerateArray().ToArray();
            var group = Assert.Single(groups);
            return decimal.Parse(group.GetProperty("outstandingAmount").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        }

        Assert.Equal(600m, await ReadOutstanding());
        Assert.Equal(600m, await ReadAgingOutstanding());

        using (var bounced = await _client.PatchAsJsonAsync(
            $"/api/companies/{_companyId}/treasury/instruments/{instrumentId}/status",
            new { status = "BOUNCED", reason = "Returned by bank in integration test" }))
            Assert.Equal(HttpStatusCode.OK, bounced.StatusCode);

        Assert.Equal(1000m, await ReadOutstanding());
        Assert.Equal(1000m, await ReadAgingOutstanding());

        using (var settlements = await _client.GetAsync(
            $"/api/companies/{_companyId}/invoices/{invoiceId}/settlements"))
        {
            Assert.Equal(HttpStatusCode.OK, settlements.StatusCode);
            using var body = JsonDocument.Parse(await settlements.Content.ReadAsStringAsync());
            var reversed = Assert.Single(body.RootElement.EnumerateArray(),
                x => x.GetProperty("id").GetGuid() == settlementId);
            Assert.True(reversed.GetProperty("isReversed").GetBoolean());
            Assert.Equal("Returned by bank in integration test", reversed.GetProperty("reversalReason").GetString());
        }

        using (var forbiddenDraft = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/invoices/{invoiceId}/settlements/{settlementId}/accounting-draft",
            new
            {
                fiscalPeriodId = Guid.NewGuid(), entryNumber = "REV-" + suffix, entryDate = today,
                counterpartyAccountId = Guid.NewGuid(), cashOrBankAccountId = Guid.NewGuid()
            }))
            Assert.Equal(HttpStatusCode.NotFound, forbiddenDraft.StatusCode);

        using (var replacementSettlement = await _client.PostAsJsonAsync(
            $"/api/companies/{_companyId}/invoices/{invoiceId}/settlements",
            new { settlementDate = today, amount = "1000", reference = "replacement-payment", description = "Replacement after cheque bounce" }))
            Assert.Equal(HttpStatusCode.Created, replacementSettlement.StatusCode);

        Assert.Equal(0m, await ReadOutstanding());
        Assert.Empty(await ReadAgingGroups());

        async Task<JsonElement[]> ReadAgingGroups()
        {
            using var response = await _client.GetAsync(
                $"/api/companies/{_companyId}/invoices/aging?asOf={today:yyyy-MM-dd}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return body.RootElement.GetProperty("groups").EnumerateArray().Select(x => x.Clone()).ToArray();
        }
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
            await _factory.DisposeAsync();

        if (string.IsNullOrWhiteSpace(_connectionString))
            return;

        await using var dataSource = NpgsqlDataSource.Create(_connectionString);
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        // The integration fixture uses a privileged setup connection. Disable append-only
        // domain triggers only inside this teardown transaction so test-owned rows can be removed.
        await using (var disable = new NpgsqlCommand("""
            ALTER TABLE treasury_instrument_invoice_allocation_reversals DISABLE TRIGGER USER;
            ALTER TABLE treasury_instrument_invoice_allocations DISABLE TRIGGER USER;
            ALTER TABLE invoice_settlements DISABLE TRIGGER USER;
            ALTER TABLE invoice_documents DISABLE TRIGGER USER;
            ALTER TABLE invoice_lines DISABLE TRIGGER USER;
            ALTER TABLE company_currencies DISABLE TRIGGER USER;
            """, connection, transaction))
            await disable.ExecuteNonQueryAsync();

        foreach (var statement in new[]
        {
            "DELETE FROM company_invitations WHERE tenant_id=@tenant",
            "DELETE FROM audit_events WHERE tenant_id=@tenant",
            "DELETE FROM treasury_instrument_invoice_allocation_reversals WHERE tenant_id=@tenant",
            "DELETE FROM treasury_instrument_invoice_allocations WHERE tenant_id=@tenant",
            "DELETE FROM invoice_settlements WHERE tenant_id=@tenant",
            "DELETE FROM invoice_lines WHERE tenant_id=@tenant",
            "DELETE FROM invoice_documents WHERE tenant_id=@tenant",
            "DELETE FROM treasury_instruments WHERE tenant_id=@tenant",
            "DELETE FROM business_partners WHERE tenant_id=@tenant",
            "DELETE FROM fixed_account_details WHERE tenant_id=@tenant",
            "DELETE FROM company_memberships WHERE tenant_id=@tenant",
            "DELETE FROM accounts WHERE tenant_id=@tenant AND parent_account_id IS NOT NULL",
            "DELETE FROM accounts WHERE tenant_id=@tenant",
            "DELETE FROM company_currencies WHERE tenant_id=@tenant",
            "DELETE FROM companies WHERE tenant_id=@tenant",
            "DELETE FROM tenants WHERE id=@tenant"
        })
        {
            await using var command = new NpgsqlCommand(statement, connection, transaction);
            command.Parameters.AddWithValue("tenant", _tenantId);
            await command.ExecuteNonQueryAsync();
        }

        await using (var enable = new NpgsqlCommand("""
            ALTER TABLE treasury_instrument_invoice_allocation_reversals ENABLE TRIGGER USER;
            ALTER TABLE treasury_instrument_invoice_allocations ENABLE TRIGGER USER;
            ALTER TABLE invoice_settlements ENABLE TRIGGER USER;
            ALTER TABLE invoice_documents ENABLE TRIGGER USER;
            ALTER TABLE invoice_lines ENABLE TRIGGER USER;
            ALTER TABLE company_currencies ENABLE TRIGGER USER;
            """, connection, transaction))
            await enable.ExecuteNonQueryAsync();

        await transaction.CommitAsync();
    }


    private string CreateTokenWithEmail(string email, Guid actorId, bool emailVerified = true)
    {
        static string Encode(byte[] value) =>
            Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" })));
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["aud"] = Audience,
            ["exp"] = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds(),
            ["tenant_id"] = _tenantId,
            ["sub"] = actorId,
            ["email"] = email,
            ["email_verified"] = emailVerified
        };
        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(claims)));
        var unsigned = $"{header}.{payload}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(SigningKey));
        var signature = Encode(hmac.ComputeHash(Encoding.UTF8.GetBytes(unsigned)));
        return $"{unsigned}.{signature}";
    }

    private string CreateTokenWithClaims(
        bool includeTenant = true,
        bool includeSubject = true,
        DateTimeOffset? expiresAt = null)
    {
        static string Encode(byte[] value) =>
            Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" })));
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["aud"] = Audience,
            ["exp"] = (expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10)).ToUnixTimeSeconds()
        };
        if (includeTenant) claims["tenant_id"] = _tenantId;
        if (includeSubject) claims["sub"] = _actorId;

        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(claims)));
        var unsigned = $"{header}.{payload}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(SigningKey));
        var signature = Encode(hmac.ComputeHash(Encoding.UTF8.GetBytes(unsigned)));
        return $"{unsigned}.{signature}";
    }

    private string CreateToken(Guid? tenantId = null, Guid? actorId = null)
    {
        static string Encode(byte[] value) =>
            Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" })));
        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            iss = Issuer,
            aud = Audience,
            exp = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds(),
            tenant_id = tenantId ?? _tenantId,
            sub = actorId ?? _actorId
        })));
        var unsigned = $"{header}.{payload}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(SigningKey));
        var signature = Encode(hmac.ComputeHash(Encoding.UTF8.GetBytes(unsigned)));
        return $"{unsigned}.{signature}";
    }
}
