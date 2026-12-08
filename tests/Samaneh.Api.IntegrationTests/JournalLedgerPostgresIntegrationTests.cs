using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace Samaneh.Api.IntegrationTests;

/// <summary>
/// Exercises the complete account -> journal -> approval -> posting -> ledger
/// path against the migrated PostgreSQL integration database.
/// Uses a unique tenant/company per test; CI provisions a disposable database.
/// </summary>
public sealed class JournalLedgerPostgresIntegrationTests : IAsyncLifetime
{
    private const string SigningKey = "samaneh-journal-ledger-integration-signing-key";
    private const string Issuer = "samaneh-journal-ledger-integration-tests";
    private const string Audience = "samaneh-journal-ledger-api";
    private readonly string? _connectionString = Environment.GetEnvironmentVariable("SAMANEH_ACCOUNT_TEST_CONNECTION");
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _companyId = Guid.NewGuid();
    private readonly Guid _accountantId = Guid.NewGuid();
    private readonly Guid _approverId = Guid.NewGuid();
    private readonly Guid _posterId = Guid.NewGuid();
    private readonly Guid _periodId = Guid.NewGuid();
    private WebApplicationFactory<Program>? _factory;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString))
            return;

        await using var dataSource = NpgsqlDataSource.Create(_connectionString);
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using (var tenant = new NpgsqlCommand("""
            INSERT INTO tenants(id, tenant_code, display_name)
            VALUES (@tenant, @code, 'Journal ledger end-to-end integration')
            """, connection, transaction))
        {
            tenant.Parameters.AddWithValue("tenant", _tenantId);
            tenant.Parameters.AddWithValue("code", "JLED-" + _tenantId.ToString("N"));
            await tenant.ExecuteNonQueryAsync();
        }

        await using (var company = new NpgsqlCommand("""
            INSERT INTO companies(id, tenant_id, company_code, legal_name, functional_currency)
            VALUES (@company, @tenant, 'MAIN', 'Journal ledger integration', 'IRR')
            """, connection, transaction))
        {
            company.Parameters.AddWithValue("tenant", _tenantId);
            company.Parameters.AddWithValue("company", _companyId);
            await company.ExecuteNonQueryAsync();
        }

        await using (var period = new NpgsqlCommand("""
            INSERT INTO fiscal_periods(id, tenant_id, company_id, period_code, starts_on, ends_on, period_status)
            VALUES (@period, @tenant, @company, @code, @starts, @ends, 'OPEN')
            """, connection, transaction))
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            period.Parameters.AddWithValue("period", _periodId);
            period.Parameters.AddWithValue("tenant", _tenantId);
            period.Parameters.AddWithValue("company", _companyId);
            period.Parameters.AddWithValue("code", "FY-" + _periodId.ToString("N")[..8]);
            period.Parameters.AddWithValue("starts", today.AddDays(-2));
            period.Parameters.AddWithValue("ends", today.AddDays(2));
            await period.ExecuteNonQueryAsync();
        }

        foreach (var (actor, role) in new[]
        {
            (_accountantId, "FINANCE_ACCOUNTANT"),
            (_approverId, "FINANCE_APPROVER"),
            (_posterId, "FINANCE_POSTER")
        })
        {
            await using var membership = new NpgsqlCommand("""
                INSERT INTO company_memberships(tenant_id, company_id, user_id, role_code, is_active)
                VALUES (@tenant, @company, @actor, @role, true)
                """, connection, transaction);
            membership.Parameters.AddWithValue("tenant", _tenantId);
            membership.Parameters.AddWithValue("company", _companyId);
            membership.Parameters.AddWithValue("actor", actor);
            membership.Parameters.AddWithValue("role", role);
            await membership.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", _connectionString);
            builder.UseSetting("Authentication:SigningKey", SigningKey);
            builder.UseSetting("Authentication:Issuer", Issuer);
            builder.UseSetting("Authentication:Audience", Audience);
        });
    }

    [Fact]
    public async Task JournalPosting_RequiresSeparateActors_AndReconcilesToLedgerAndTrialBalance()
    {
        if (_factory is null)
            return; // CI runs this test with SAMANEH_ACCOUNT_TEST_CONNECTION configured.

        using var accountant = CreateClient(_accountantId);
        using var approver = CreateClient(_approverId);
        using var poster = CreateClient(_posterId);

        var accountsRoute = $"/api/companies/{_companyId}/accounts/";
        var assetRootId = await CreateAccount(accountant, accountsRoute, "100", "دارایی‌ها", 1, null, "ASSET", "DEBIT", false);
        var equityRootId = await CreateAccount(accountant, accountsRoute, "300", "حقوق مالکانه", 1, null, "EQUITY", "CREDIT", false);
        var cashAccountId = await CreateAccount(accountant, accountsRoute, "101", "بانک", 2, assetRootId, "ASSET", "DEBIT", true);
        var equityAccountId = await CreateAccount(accountant, accountsRoute, "301", "سرمایه", 2, equityRootId, "EQUITY", "CREDIT", true);

        const decimal amount = 123456789012.12345678m;
        var journalRoute = $"/api/companies/{_companyId}/journal-entries/";
        var request = new
        {
            entryNumber = "E2E-" + _tenantId.ToString("N")[..10],
            entryDate = DateOnly.FromDateTime(DateTime.UtcNow),
            fiscalPeriodId = _periodId,
            currencyCode = "IRR",
            description = "آزمون انتها به انتهای ثبت سند و دفتر کل",
            idempotencyKey = "E2E-" + _tenantId.ToString("N"),
            lines = new[]
            {
                new { accountId = cashAccountId, debitAmount = amount, creditAmount = 0m,
                    description = "واریز به بانک", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() },
                new { accountId = equityAccountId, debitAmount = 0m, creditAmount = amount,
                    description = "سرمایه", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() }
            }
        };

        Guid journalId;
        using (var create = await accountant.PostAsJsonAsync(journalRoute, request))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var payload = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            journalId = payload.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("DRAFT", payload.RootElement.GetProperty("status").GetString());
        }

        // Idempotent replay must return the same draft, not create a duplicate.
        using (var replay = await accountant.PostAsJsonAsync(journalRoute, request))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var payload = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(journalId, payload.RootElement.GetProperty("id").GetGuid());
            Assert.True(payload.RootElement.GetProperty("reused").GetBoolean());
        }

        using (var submit = await accountant.PostAsync($"{journalRoute}{journalId}/submit", null))
            Assert.Equal(HttpStatusCode.OK, submit.StatusCode);

        // Maker-checker: the creator cannot approve their own journal.
        using (var selfApprove = await accountant.PostAsync($"{journalRoute}{journalId}/approve", null))
            Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);

        using (var approve = await approver.PostAsync($"{journalRoute}{journalId}/approve", null))
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        // Posting must be performed by a third actor, distinct from creator and approver.
        using (var selfPost = await approver.PostAsync($"{journalRoute}{journalId}/post", null))
            Assert.Equal(HttpStatusCode.Forbidden, selfPost.StatusCode);

        using (var post = await poster.PostAsync($"{journalRoute}{journalId}/post", null))
        {
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);
            using var payload = JsonDocument.Parse(await post.Content.ReadAsStringAsync());
            Assert.Equal("POSTED", payload.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, payload.RootElement.GetProperty("ledgerLines").GetInt64());
            Assert.Equal(amount, payload.RootElement.GetProperty("debitTotal").GetString() is { } debitTotalText ? decimal.Parse(debitTotalText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, payload.RootElement.GetProperty("creditTotal").GetString() is { } creditTotalText ? decimal.Parse(creditTotalText, CultureInfo.InvariantCulture) : 0m);
        }

        using (var details = await accountant.GetAsync($"{journalRoute}{journalId}"))
        {
            Assert.Equal(HttpStatusCode.OK, details.StatusCode);
            using var payload = JsonDocument.Parse(await details.Content.ReadAsStringAsync());
            Assert.Equal("POSTED", payload.RootElement.GetProperty("journal").GetProperty("status").GetString());
            Assert.Equal(2, payload.RootElement.GetProperty("lines").GetArrayLength());
        }

        using (var trialBalance = await accountant.GetAsync(
            $"/api/companies/{_companyId}/ledger/trial-balance?fiscalPeriodId={_periodId}"))
        {
            Assert.Equal(HttpStatusCode.OK, trialBalance.StatusCode);
            using var payload = JsonDocument.Parse(await trialBalance.Content.ReadAsStringAsync());
            Assert.True(payload.RootElement.GetProperty("isBalanced").GetBoolean());
            Assert.Equal(amount, payload.RootElement.GetProperty("debitTotal").GetString() is { } debitTotalText ? decimal.Parse(debitTotalText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, payload.RootElement.GetProperty("creditTotal").GetString() is { } creditTotalText ? decimal.Parse(creditTotalText, CultureInfo.InvariantCulture) : 0m);
            var rows = payload.RootElement.GetProperty("rows");
            var cash = rows.EnumerateArray().Single(x => x.GetProperty("accountId").GetGuid() == cashAccountId);
            var equity = rows.EnumerateArray().Single(x => x.GetProperty("accountId").GetGuid() == equityAccountId);
            Assert.Equal(amount, cash.GetProperty("debit").GetString() is { } debitText ? decimal.Parse(debitText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(0m, cash.GetProperty("credit").GetString() is { } creditText ? decimal.Parse(creditText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(0m, equity.GetProperty("debit").GetString() is { } debitText ? decimal.Parse(debitText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, equity.GetProperty("credit").GetString() is { } creditText ? decimal.Parse(creditText, CultureInfo.InvariantCulture) : 0m);
        }

        using (var activity = await accountant.GetAsync(
            $"/api/companies/{_companyId}/ledger/accounts/{cashAccountId}/activity?fiscalPeriodId={_periodId}"))
        {
            Assert.Equal(HttpStatusCode.OK, activity.StatusCode);
            using var payload = JsonDocument.Parse(await activity.Content.ReadAsStringAsync());
            Assert.Equal(1, payload.RootElement.GetProperty("totalRows").GetInt64());
            var row = payload.RootElement.GetProperty("rows")[0];
            Assert.Equal(amount, row.GetProperty("debit").GetString() is { } debitText ? decimal.Parse(debitText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(0m, row.GetProperty("credit").GetString() is { } creditText ? decimal.Parse(creditText, CultureInfo.InvariantCulture) : 0m);
        }
    }

    [Fact]
    public async Task Reversal_CreatesAuditableOppositeJournal_AndOffsetsPostedLedgerMovements()
    {
        if (_factory is null)
            return; // CI provisions the migrated PostgreSQL integration database.

        using var accountant = CreateClient(_accountantId);
        using var approver = CreateClient(_approverId);
        using var poster = CreateClient(_posterId);

        var accountsRoute = $"/api/companies/{_companyId}/accounts/";
        var assetRootId = await CreateAccount(accountant, accountsRoute, "110", "دارایی‌ها", 1, null, "ASSET", "DEBIT", false);
        var equityRootId = await CreateAccount(accountant, accountsRoute, "310", "حقوق مالکانه", 1, null, "EQUITY", "CREDIT", false);
        var cashAccountId = await CreateAccount(accountant, accountsRoute, "111", "بانک", 2, assetRootId, "ASSET", "DEBIT", true);
        var equityAccountId = await CreateAccount(accountant, accountsRoute, "311", "سرمایه", 2, equityRootId, "EQUITY", "CREDIT", true);

        const decimal amount = 987654321.12345678m;
        var journalRoute = $"/api/companies/{_companyId}/journal-entries/";
        var originalRequest = new
        {
            entryNumber = "REV-SRC-" + _tenantId.ToString("N")[..8],
            entryDate = DateOnly.FromDateTime(DateTime.UtcNow),
            fiscalPeriodId = _periodId,
            currencyCode = "IRR",
            description = "سند مبنا برای آزمون برگشت",
            idempotencyKey = "REV-SRC-" + _tenantId.ToString("N"),
            lines = new[]
            {
                new { accountId = cashAccountId, debitAmount = amount, creditAmount = 0m,
                    description = "افزایش بانک", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() },
                new { accountId = equityAccountId, debitAmount = 0m, creditAmount = amount,
                    description = "افزایش سرمایه", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() }
            }
        };

        Guid sourceJournalId;
        using (var create = await accountant.PostAsJsonAsync(journalRoute, originalRequest))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var payload = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            sourceJournalId = payload.RootElement.GetProperty("id").GetGuid();
        }
        using (var submit = await accountant.PostAsync($"{journalRoute}{sourceJournalId}/submit", null))
            Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        using (var approve = await approver.PostAsync($"{journalRoute}{sourceJournalId}/approve", null))
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using (var post = await poster.PostAsync($"{journalRoute}{sourceJournalId}/post", null))
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);

        var reversalRoute = $"{journalRoute}{sourceJournalId}/reverse";
        var reversalRequest = new
        {
            entryNumber = "REV-" + _tenantId.ToString("N")[..10],
            entryDate = DateOnly.FromDateTime(DateTime.UtcNow),
            fiscalPeriodId = _periodId,
            idempotencyKey = "REV-" + _tenantId.ToString("N"),
            description = "برگشت کامل سند مبنا"
        };

        Guid reversalJournalId;
        using (var reverse = await accountant.PostAsJsonAsync(reversalRoute, reversalRequest))
        {
            Assert.Equal(HttpStatusCode.Created, reverse.StatusCode);
            using var payload = JsonDocument.Parse(await reverse.Content.ReadAsStringAsync());
            reversalJournalId = payload.RootElement.GetProperty("id").GetGuid();
            Assert.Equal(sourceJournalId, payload.RootElement.GetProperty("sourceJournalId").GetGuid());
            Assert.Equal("DRAFT", payload.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, payload.RootElement.GetProperty("lineCount").GetInt64());
        }

        // Exact replay returns the same reversal; a different request cannot create a second one.
        using (var replay = await accountant.PostAsJsonAsync(reversalRoute, reversalRequest))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var payload = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(reversalJournalId, payload.RootElement.GetProperty("id").GetGuid());
            Assert.True(payload.RootElement.GetProperty("reused").GetBoolean());
        }
        using (var duplicate = await accountant.PostAsJsonAsync(reversalRoute, new
        {
            entryNumber = "REV-OTHER-" + _tenantId.ToString("N")[..8],
            entryDate = DateOnly.FromDateTime(DateTime.UtcNow),
            fiscalPeriodId = _periodId,
            idempotencyKey = "REV-OTHER-" + _tenantId.ToString("N"),
            description = "تلاش برای برگشت دوم"
        }))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        // A reversal remains subject to the same maker-checker and third-party posting controls.
        using (var submit = await accountant.PostAsync($"{journalRoute}{reversalJournalId}/submit", null))
            Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        using (var selfApprove = await accountant.PostAsync($"{journalRoute}{reversalJournalId}/approve", null))
            Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);
        using (var approve = await approver.PostAsync($"{journalRoute}{reversalJournalId}/approve", null))
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using (var selfPost = await approver.PostAsync($"{journalRoute}{reversalJournalId}/post", null))
            Assert.Equal(HttpStatusCode.Forbidden, selfPost.StatusCode);
        using (var post = await poster.PostAsync($"{journalRoute}{reversalJournalId}/post", null))
        {
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);
            using var payload = JsonDocument.Parse(await post.Content.ReadAsStringAsync());
            Assert.Equal("POSTED", payload.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, payload.RootElement.GetProperty("ledgerLines").GetInt64());
            Assert.Equal(amount, payload.RootElement.GetProperty("debitTotal").GetString() is { } debitTotalText ? decimal.Parse(debitTotalText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, payload.RootElement.GetProperty("creditTotal").GetString() is { } creditTotalText ? decimal.Parse(creditTotalText, CultureInfo.InvariantCulture) : 0m);
        }

        // The source journal remains immutable and both journals remain independently queryable.
        using (var sourceDetails = await accountant.GetAsync($"{journalRoute}{sourceJournalId}"))
        {
            Assert.Equal(HttpStatusCode.OK, sourceDetails.StatusCode);
            using var payload = JsonDocument.Parse(await sourceDetails.Content.ReadAsStringAsync());
            Assert.Equal("POSTED", payload.RootElement.GetProperty("journal").GetProperty("status").GetString());
        }
        using (var reversalDetails = await accountant.GetAsync($"{journalRoute}{reversalJournalId}"))
        {
            Assert.Equal(HttpStatusCode.OK, reversalDetails.StatusCode);
            using var payload = JsonDocument.Parse(await reversalDetails.Content.ReadAsStringAsync());
            Assert.Equal("POSTED", payload.RootElement.GetProperty("journal").GetProperty("status").GetString());
            var lines = payload.RootElement.GetProperty("lines");
            Assert.Equal(2, lines.GetArrayLength());
            Assert.Equal(amount, lines[0].GetProperty("credit").GetString() is { } creditText ? decimal.Parse(creditText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, lines[1].GetProperty("debit").GetString() is { } debitText ? decimal.Parse(debitText, CultureInfo.InvariantCulture) : 0m);
        }

        using (var trialBalance = await accountant.GetAsync(
            $"/api/companies/{_companyId}/ledger/trial-balance?fiscalPeriodId={_periodId}"))
        {
            Assert.Equal(HttpStatusCode.OK, trialBalance.StatusCode);
            using var payload = JsonDocument.Parse(await trialBalance.Content.ReadAsStringAsync());
            Assert.True(payload.RootElement.GetProperty("isBalanced").GetBoolean());
            Assert.Equal(amount * 2m, payload.RootElement.GetProperty("debitTotal").GetString() is { } debitTotalText ? decimal.Parse(debitTotalText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount * 2m, payload.RootElement.GetProperty("creditTotal").GetString() is { } creditTotalText ? decimal.Parse(creditTotalText, CultureInfo.InvariantCulture) : 0m);
            var rows = payload.RootElement.GetProperty("rows");
            var cash = rows.EnumerateArray().Single(x => x.GetProperty("accountId").GetGuid() == cashAccountId);
            var equity = rows.EnumerateArray().Single(x => x.GetProperty("accountId").GetGuid() == equityAccountId);
            Assert.Equal(amount, cash.GetProperty("debit").GetString() is { } debitText ? decimal.Parse(debitText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, cash.GetProperty("credit").GetString() is { } creditText ? decimal.Parse(creditText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(0m, cash.GetProperty("debitBalance").GetString() is { } debitBalanceText ? decimal.Parse(debitBalanceText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(0m, cash.GetProperty("creditBalance").GetString() is { } creditBalanceText ? decimal.Parse(creditBalanceText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, equity.GetProperty("debit").GetString() is { } debitText ? decimal.Parse(debitText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(amount, equity.GetProperty("credit").GetString() is { } creditText ? decimal.Parse(creditText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(0m, equity.GetProperty("debitBalance").GetString() is { } debitBalanceText ? decimal.Parse(debitBalanceText, CultureInfo.InvariantCulture) : 0m);
            Assert.Equal(0m, equity.GetProperty("creditBalance").GetString() is { } creditBalanceText ? decimal.Parse(creditBalanceText, CultureInfo.InvariantCulture) : 0m);
        }

        using (var activity = await accountant.GetAsync(
            $"/api/companies/{_companyId}/ledger/accounts/{cashAccountId}/activity?fiscalPeriodId={_periodId}&pageSize=10"))
        {
            Assert.Equal(HttpStatusCode.OK, activity.StatusCode);
            using var payload = JsonDocument.Parse(await activity.Content.ReadAsStringAsync());
            Assert.Equal(2, payload.RootElement.GetProperty("totalRows").GetInt64());
            var rows = payload.RootElement.GetProperty("rows");
            Assert.Contains(rows.EnumerateArray(), row => row.GetProperty("debit").GetString() is { } debitText ? decimal.Parse(debitText, CultureInfo.InvariantCulture) : 0m == amount);
            Assert.Contains(rows.EnumerateArray(), row => row.GetProperty("credit").GetString() is { } creditText ? decimal.Parse(creditText, CultureInfo.InvariantCulture) : 0m == amount);
        }
    }

    private async Task<Guid> CreateAccount(
        HttpClient client, string route, string code, string name, int level,
        Guid? parentId, string accountClass, string normalBalance, bool postable)
    {
        using var response = await client.PostAsJsonAsync(route, new
        {
            code, name, level, parentId, accountClass, normalBalance,
            detailMode = "NONE", isPostable = postable
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("id").GetGuid();
    }

    private HttpClient CreateClient(Guid actorId)
    {
        var client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(actorId));
        return client;
    }

    private string CreateToken(Guid actorId)
    {
        static string Encode(byte[] value) =>
            Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" })));
        var payload = Encode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            iss = Issuer,
            aud = Audience,
            exp = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds(),
            tenant_id = _tenantId,
            sub = actorId
        })));
        var unsigned = $"{header}.{payload}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(SigningKey));
        return $"{unsigned}.{Encode(hmac.ComputeHash(Encoding.UTF8.GetBytes(unsigned)))}";
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();

        // Posted ledger rows are intentionally append-only. The CI job provisions
        // a fresh PostgreSQL database for this suite, so its unique test tenant is
        // discarded with that database rather than bypassing production guards.
    }
}
