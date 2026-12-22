using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;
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
    private readonly Guid _nextPeriodId = Guid.NewGuid();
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

        await using (var nextPeriod = new NpgsqlCommand("""
            INSERT INTO fiscal_periods(id, tenant_id, company_id, period_code, starts_on, ends_on, period_status)
            VALUES (@period, @tenant, @company, @code, @starts, @ends, 'OPEN')
            """, connection, transaction))
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            nextPeriod.Parameters.AddWithValue("period", _nextPeriodId);
            nextPeriod.Parameters.AddWithValue("tenant", _tenantId);
            nextPeriod.Parameters.AddWithValue("company", _companyId);
            nextPeriod.Parameters.AddWithValue("code", "FY-NEXT-" + _nextPeriodId.ToString("N")[..8]);
            nextPeriod.Parameters.AddWithValue("starts", today.AddDays(3));
            nextPeriod.Parameters.AddWithValue("ends", today.AddDays(367));
            await nextPeriod.ExecuteNonQueryAsync();
        }

        foreach (var (actor, role) in new[]
        {
            (_accountantId, "FINANCE_ADMIN"),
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
            Assert.Equal(amount, ReadDecimal(payload.RootElement.GetProperty("debitTotal")));
            Assert.Equal(amount, ReadDecimal(payload.RootElement.GetProperty("creditTotal")));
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
            Assert.Equal(amount, ReadDecimal(payload.RootElement.GetProperty("debitTotal")));
            Assert.Equal(amount, ReadDecimal(payload.RootElement.GetProperty("creditTotal")));
            var rows = payload.RootElement.GetProperty("rows");
            var cash = rows.EnumerateArray().Single(x => x.GetProperty("accountId").GetGuid() == cashAccountId);
            var equity = rows.EnumerateArray().Single(x => x.GetProperty("accountId").GetGuid() == equityAccountId);
            Assert.Equal(amount, ReadDecimal(cash.GetProperty("debit")));
            Assert.Equal(0m, ReadDecimal(cash.GetProperty("credit")));
            Assert.Equal(0m, ReadDecimal(equity.GetProperty("debit")));
            Assert.Equal(amount, ReadDecimal(equity.GetProperty("credit")));
        }

        using (var activity = await accountant.GetAsync(
            $"/api/companies/{_companyId}/ledger/accounts/{cashAccountId}/activity?fiscalPeriodId={_periodId}"))
        {
            Assert.Equal(HttpStatusCode.OK, activity.StatusCode);
            using var payload = JsonDocument.Parse(await activity.Content.ReadAsStringAsync());
            Assert.Equal(1, payload.RootElement.GetProperty("totalRows").GetInt64());
            var row = payload.RootElement.GetProperty("rows")[0];
            Assert.Equal(amount, ReadDecimal(row.GetProperty("debit")));
            Assert.Equal(0m, ReadDecimal(row.GetProperty("credit")));
        }
    }

    [Fact]
    public async Task YearEndClosing_LocksSourcePeriod_CarriesForwardAndReconcilesOpeningBalances()
    {
        if (_factory is null)
            return; // CI provisions the migrated PostgreSQL integration database.

        using var accountant = CreateClient(_accountantId);
        using var approver = CreateClient(_approverId);
        using var poster = CreateClient(_posterId);

        var accountsRoute = $"/api/companies/{_companyId}/accounts/";
        var assetRootId = await CreateAccount(accountant, accountsRoute, "100", "دارایی‌ها", 1, null, "ASSET", "DEBIT", false);
        var equityRootId = await CreateAccount(accountant, accountsRoute, "300", "حقوق مالکانه", 1, null, "EQUITY", "CREDIT", false);
        var revenueRootId = await CreateAccount(accountant, accountsRoute, "400", "درآمدها", 1, null, "REVENUE", "CREDIT", false);
        var expenseRootId = await CreateAccount(accountant, accountsRoute, "500", "هزینه‌ها", 1, null, "EXPENSE", "DEBIT", false);
        var cashId = await CreateAccount(accountant, accountsRoute, "101", "بانک", 2, assetRootId, "ASSET", "DEBIT", true);
        var capitalId = await CreateAccount(accountant, accountsRoute, "301", "سرمایه", 2, equityRootId, "EQUITY", "CREDIT", true);
        var retainedEarningsId = await CreateAccount(accountant, accountsRoute, "302", "سود انباشته", 2, equityRootId, "EQUITY", "CREDIT", true);
        var salesId = await CreateAccount(accountant, accountsRoute, "401", "فروش", 2, revenueRootId, "REVENUE", "CREDIT", true);
        var expenseId = await CreateAccount(accountant, accountsRoute, "501", "هزینه عملیاتی", 2, expenseRootId, "EXPENSE", "DEBIT", true);

        const decimal amountCash = 500m;
        const decimal amountExpense = 100m;
        const decimal amountRevenue = 300m;
        const decimal amountCapital = 300m;
        var journalRoute = $"/api/companies/{_companyId}/journal-entries/";
        var sourceRequest = new
        {
            entryNumber = "FY-SRC-" + _tenantId.ToString("N")[..8],
            entryDate = DateOnly.FromDateTime(DateTime.UtcNow),
            fiscalPeriodId = _periodId,
            currencyCode = "IRR",
            description = "ثبت‌های عملیاتی برای آزمون بستن سال",
            idempotencyKey = "FY-SRC-" + _tenantId.ToString("N"),
            lines = new[]
            {
                new { accountId = cashId, debitAmount = amountCash, creditAmount = 0m, description = "بانک", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() },
                new { accountId = expenseId, debitAmount = amountExpense, creditAmount = 0m, description = "هزینه", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() },
                new { accountId = salesId, debitAmount = 0m, creditAmount = amountRevenue, description = "فروش", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() },
                new { accountId = capitalId, debitAmount = 0m, creditAmount = amountCapital, description = "سرمایه", fixedDetailId = (Guid?)null, dimensionIds = Array.Empty<Guid>() }
            }
        };

        Guid sourceJournalId;
        using (var create = await accountant.PostAsJsonAsync(journalRoute, sourceRequest))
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

        Guid closingJournalId;
        using (var closing = await accountant.PostAsJsonAsync(
            $"/api/companies/{_companyId}/year-end-closings",
            new
            {
                entryNumber = "FY-CLOSE-" + _tenantId.ToString("N")[..8],
                fiscalPeriodId = _periodId,
                retainedEarningsAccountId = retainedEarningsId,
                description = "بستن حساب‌های موقت آزمون",
                idempotencyKey = "FY-CLOSE-" + _tenantId.ToString("N")
            }))
        {
            Assert.Equal(HttpStatusCode.Created, closing.StatusCode);
            using var payload = JsonDocument.Parse(await closing.Content.ReadAsStringAsync());
            closingJournalId = payload.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("CLOSING", payload.RootElement.GetProperty("journalType").GetString());
            Assert.Equal(3, payload.RootElement.GetProperty("lineCount").GetInt32());
            Assert.Equal(-200m, ReadDecimal(payload.RootElement.GetProperty("netDebit")));
        }

        using (var submit = await accountant.PostAsync($"{journalRoute}{closingJournalId}/submit", null))
            Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        using (var approve = await approver.PostAsync($"{journalRoute}{closingJournalId}/approve", null))
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using (var post = await poster.PostAsync($"{journalRoute}{closingJournalId}/post", null))
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);

        using (var close = await accountant.PostAsync(
            $"/api/companies/{_companyId}/fiscal-periods/{_periodId}/close", null))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
            using var payload = JsonDocument.Parse(await close.Content.ReadAsStringAsync());
            Assert.Equal("CLOSED", payload.RootElement.GetProperty("status").GetString());
        }
        using (var lockPeriod = await accountant.PostAsync(
            $"/api/companies/{_companyId}/fiscal-periods/{_periodId}/lock", null))
        {
            Assert.Equal(HttpStatusCode.OK, lockPeriod.StatusCode);
            using var payload = JsonDocument.Parse(await lockPeriod.Content.ReadAsStringAsync());
            Assert.Equal("LOCKED", payload.RootElement.GetProperty("status").GetString());
        }

        Guid openingJournalId;
        using (var carry = await accountant.PostAsJsonAsync(
            $"/api/companies/{_companyId}/carry-forwards",
            new
            {
                sourceFiscalPeriodId = _periodId,
                targetFiscalPeriodId = _nextPeriodId,
                entryNumber = "FY-OPEN-" + _tenantId.ToString("N")[..8],
                description = "انتقال مانده به دوره بعد",
                idempotencyKey = "FY-OPEN-" + _tenantId.ToString("N")
            }))
        {
            Assert.Equal(HttpStatusCode.Created, carry.StatusCode);
            using var payload = JsonDocument.Parse(await carry.Content.ReadAsStringAsync());
            openingJournalId = payload.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("OPENING", payload.RootElement.GetProperty("journalType").GetString());
            Assert.Equal(3, payload.RootElement.GetProperty("lineCount").GetInt32());
            Assert.Equal(500m, ReadDecimal(payload.RootElement.GetProperty("debitTotal")));
            Assert.Equal(500m, ReadDecimal(payload.RootElement.GetProperty("creditTotal")));
        }

        using (var submit = await accountant.PostAsync($"{journalRoute}{openingJournalId}/submit", null))
            Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        using (var approve = await approver.PostAsync($"{journalRoute}{openingJournalId}/approve", null))
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using (var post = await poster.PostAsync($"{journalRoute}{openingJournalId}/post", null))
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);

        using (var reconciliation = await accountant.GetAsync(
            $"/api/companies/{_companyId}/carry-forwards/{openingJournalId}/reconciliation"))
        {
            Assert.Equal(HttpStatusCode.OK, reconciliation.StatusCode);
            using var payload = JsonDocument.Parse(await reconciliation.Content.ReadAsStringAsync());
            Assert.True(payload.RootElement.GetProperty("matched").GetBoolean());
            Assert.True(payload.RootElement.GetProperty("isBalanced").GetBoolean());
            Assert.True(payload.RootElement.GetProperty("reconciled").GetBoolean());
            Assert.Equal(500m, ReadDecimal(payload.RootElement.GetProperty("expectedDebitTotal")));
            Assert.Equal(500m, ReadDecimal(payload.RootElement.GetProperty("openingDebitTotal")));
            Assert.Equal("LOCKED", payload.RootElement.GetProperty("sourcePeriodStatus").GetString());
            Assert.Equal("OPEN", payload.RootElement.GetProperty("targetPeriodStatus").GetString());
        }
    }

    private static decimal ReadDecimal(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
            ? decimal.Parse(value.GetString()!, CultureInfo.InvariantCulture)
            : value.GetDecimal();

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
