using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace RecipeScraper.Presentation.Security;

/// <summary>Verifies Supabase access tokens against the project's published signing keys, so no
/// Supabase secret is needed here. The project must sign with asymmetric keys (ES256 or RS256).</summary>
public static class SupabaseTokens
{
    public const string UrlSetting = "SUPABASE_URL";

    public static void AddSupabaseTokens(this IServiceCollection services, IConfiguration configuration)
    {
        var authentication = services.AddAuthentication();
        var projectUrl = configuration[UrlSetting]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(projectUrl)) return;

        var issuer = $"{projectUrl}/auth/v1";
        authentication.AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                $"{issuer}/.well-known/jwks.json", new KeySetRetriever(), new HttpDocumentRetriever());
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = issuer,
                ValidAudience = "authenticated",
                ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.RsaSha256],
            };
        });
    }

    /// <summary>Supabase publishes its keys as a bare key set rather than a full OpenID configuration.</summary>
    public sealed class KeySetRetriever : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(
            string address, IDocumentRetriever retriever, CancellationToken cancel)
        {
            var keys = new JsonWebKeySet(await retriever.GetDocumentAsync(address, cancel));
            var configuration = new OpenIdConnectConfiguration();
            foreach (var key in keys.GetSigningKeys()) configuration.SigningKeys.Add(key);
            return configuration;
        }
    }
}
