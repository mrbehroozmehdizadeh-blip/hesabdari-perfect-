using Xunit;

namespace Samaneh.Api.IntegrationTests;

public sealed class AnalyticsKpiSourcePermissionTests
{
    [Theory]
    [InlineData("inventory_movements", "INVENTORY_READ")]
    [InlineData("payroll_summary", "PAYROLL_READ")]
    [InlineData("invoice_aging", "INVOICES_READ")]
    [InlineData("treasury_instruments", "TREASURY_READ")]
    [InlineData("bank_statement_positions", "BANK_READ")]
    public void SensitiveKpiSources_RequireTheirDomainReadPermission(string source, string expectedPermission)
    {
        Assert.Equal(expectedPermission, AnalyticsKpiEndpoints.RequiredSourcePermission(source));
    }

    [Theory]
    [InlineData("general_ledger")]
    [InlineData("unknown_source")]
    public void NonSensitiveOrUnknownSources_DoNotAddDomainPermission(string source)
    {
        Assert.Null(AnalyticsKpiEndpoints.RequiredSourcePermission(source));
    }
}
