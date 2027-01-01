using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace RecipeScraper.Presentation.Security;

/// <summary>Marks an endpoint as requiring a caller to identify itself.</summary>
public sealed class RequiresCaller;

/// <summary>When <c>REQUIRE_AUTH</c> is on, admits a server holding the <c>API_KEY</c> secret
/// (<c>X-Api-Key</c>) or a signed-in user of the <c>SUPABASE_URL</c> project
/// (<c>Authorization: Bearer</c>), and refuses everyone else.</summary>
public static class AccessGate
{
    public const string HeaderName = "X-Api-Key";
    public const string KeySetting = "API_KEY";
    public const string RequireSetting = "REQUIRE_AUTH";

    private const string CallerItem = "caller";

    /// <summary>Who is calling, for rate limiting: the API key, one user, or anyone at all while
    /// authentication is off.</summary>
    public static string CallerOf(HttpContext context) => context.Items[CallerItem] as string ?? "anonymous";

    public static IApplicationBuilder UseAccessGate(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>(RequireSetting))
        {
            app.Logger.LogWarning("{Setting} is off: anyone can call this service", RequireSetting);
            return app;
        }

        var key = app.Configuration[KeySetting];
        var expected = string.IsNullOrWhiteSpace(key) ? null : Hash(key);
        var acceptsTokens = !string.IsNullOrWhiteSpace(app.Configuration[SupabaseTokens.UrlSetting]);
        if (expected is null && !acceptsTokens)
        {
            app.Logger.LogError("Neither {KeySetting} nor {UrlSetting} is set: every request except /healthz " +
                "will be refused", KeySetting, SupabaseTokens.UrlSetting);
        }

        return app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<RequiresCaller>() is null)
            {
                await next(context);
                return;
            }

            if (expected is null && !acceptsTokens)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsync("The service has no way to authenticate callers configured");
                return;
            }

            var caller = await IdentifyAsync(context, expected, acceptsTokens);
            if (caller is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("Missing or invalid credentials");
                return;
            }

            context.Items[CallerItem] = caller;
            await next(context);
        });
    }

    private static async Task<string?> IdentifyAsync(HttpContext context, byte[]? expectedKey, bool acceptsTokens)
    {
        // Comparing fixed-length hashes keeps the key's length from showing in the timing too.
        var providedKey = context.Request.Headers[HeaderName].ToString();
        if (expectedKey is not null && CryptographicOperations.FixedTimeEquals(Hash(providedKey), expectedKey))
        {
            return "api-key";
        }

        if (!acceptsTokens) return null;

        var result = await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        if (!result.Succeeded) return null;

        var user = result.Principal;
        var id = user.FindFirst("sub")?.Value;
        var isSignedIn = user.FindFirst("role")?.Value == "authenticated" &&
            !string.Equals(user.FindFirst("is_anonymous")?.Value, "true", StringComparison.OrdinalIgnoreCase);
        return isSignedIn && id is not null ? $"user:{id}" : null;
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
