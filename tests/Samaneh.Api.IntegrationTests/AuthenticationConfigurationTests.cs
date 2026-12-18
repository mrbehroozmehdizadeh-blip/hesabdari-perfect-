using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Xunit;
using Samaneh.Api;

namespace Samaneh.Api.IntegrationTests;

public sealed class AuthenticationConfigurationTests
{
    [Fact]
    public void Production_Requires_Trusted_Oidc()
    {
        var configuration = Config();
        var environment = Environment("Production");

        var error = Assert.Throws<InvalidOperationException>(() =>
            AuthenticationConfiguration.Resolve(configuration, environment));

        Assert.Contains("trusted HTTPS OIDC", error.Message);
    }

    [Fact]
    public void Production_Rejects_Local_Hs256_Even_With_Valid_Secrets()
    {
        var configuration = Config(
            ("Authentication:SigningKey", "a-valid-development-key-with-at-least-32-bytes"),
            ("Authentication:Issuer", "samaneh-local"),
            ("Authentication:Audience", "samaneh-api"));

        var error = Assert.Throws<InvalidOperationException>(() =>
            AuthenticationConfiguration.Resolve(configuration, Environment("Production")));

        Assert.Contains("trusted HTTPS OIDC", error.Message);
    }

    [Fact]
    public void Development_Allows_Explicit_Local_Hs256_Profile()
    {
        var configuration = Config(
            ("Authentication:SigningKey", "a-valid-development-key-with-at-least-32-bytes"),
            ("Authentication:Issuer", "samaneh-local"),
            ("Authentication:Audience", "samaneh-api"));

        var profile = AuthenticationConfiguration.Resolve(configuration, Environment("Development"));

        Assert.True(profile.Enabled);
        Assert.True(profile.UseLocalHmac);
        Assert.False(profile.UseOidc);
    }

    [Fact]
    public void Staging_Rejects_Local_Hs256()
    {
        var configuration = Config(
            ("Authentication:SigningKey", "a-valid-development-key-with-at-least-32-bytes"),
            ("Authentication:Issuer", "samaneh-local"),
            ("Authentication:Audience", "samaneh-api"));

        Assert.Throws<InvalidOperationException>(() =>
            AuthenticationConfiguration.Resolve(configuration, Environment("Staging")));
    }

    [Fact]
    public void Oidc_Requires_Https_Discovery_Authority()
    {
        var configuration = Config(
            ("Authentication:Authority", "http://identity.example.test"),
            ("Authentication:Audience", "samaneh-api"));

        var error = Assert.Throws<InvalidOperationException>(() =>
            AuthenticationConfiguration.Resolve(configuration, Environment("Production")));

        Assert.Contains("absolute HTTPS", error.Message);
    }

    [Fact]
    public void Production_Accepts_Https_Oidc_Profile()
    {
        var configuration = Config(
            ("Authentication:Authority", "https://identity.example.test"),
            ("Authentication:Audience", "samaneh-api"));

        var profile = AuthenticationConfiguration.Resolve(configuration, Environment("Production"));

        Assert.True(profile.Enabled);
        Assert.True(profile.UseOidc);
        Assert.False(profile.UseLocalHmac);
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(x => x.Key, x => (string?)x.Value))
            .Build();

    private static IHostEnvironment Environment(string name) => new TestHostEnvironment(name);

    private sealed class TestHostEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Samaneh.Api.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
