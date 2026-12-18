namespace Samaneh.Api;

public sealed record AuthenticationProfile(
    string? SigningKey,
    string? Authority,
    string? Audience,
    bool UseOidc,
    bool UseLocalHmac,
    bool Enabled);

public static class AuthenticationConfiguration
{
    public static AuthenticationProfile Resolve(IConfiguration configuration, IHostEnvironment environment)
    {
        var key = configuration["Authentication:SigningKey"];
        var authority = configuration["Authentication:Authority"];
        var audience = configuration["Authentication:Audience"];
        var useOidc = !string.IsNullOrWhiteSpace(authority);
        var useLocalHmac = !string.IsNullOrWhiteSpace(key);
        var enabled = useOidc || useLocalHmac;

        if (useOidc && useLocalHmac)
            throw new InvalidOperationException("Configure either Authentication:Authority (OIDC) or Authentication:SigningKey (local HS256), not both.");

        if (environment.IsProduction() && !useOidc)
            throw new InvalidOperationException("Production requires a trusted HTTPS OIDC authority; local HS256 and disabled authentication are not permitted.");

        if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing") && useLocalHmac)
            throw new InvalidOperationException("The local HS256 profile is permitted only in Development or Testing environments.");

        if (useLocalHmac && System.Text.Encoding.UTF8.GetByteCount(key!) < 32)
            throw new InvalidOperationException("Authentication:SigningKey must contain at least 32 UTF-8 bytes.");

        if (enabled && string.IsNullOrWhiteSpace(audience))
            throw new InvalidOperationException("Authentication:Audience is required when JWT authentication is enabled.");

        if (useLocalHmac && string.IsNullOrWhiteSpace(configuration["Authentication:Issuer"]))
            throw new InvalidOperationException("Authentication:Issuer is required for local HS256 authentication.");

        if (useOidc && (!Uri.TryCreate(authority, UriKind.Absolute, out var authorityUri) || authorityUri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Authentication:Authority must be an absolute HTTPS OIDC authority.");

        return new AuthenticationProfile(key, authority, audience, useOidc, useLocalHmac, enabled);
    }
}
