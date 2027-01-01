using System.Security.Cryptography;
using System.Text;

namespace RecipeScraper.Presentation.Security;

/// <summary>Marks an endpoint as requiring the shared secret.</summary>
public sealed class RequiresApiKey;

/// <summary>Checks the <c>X-Api-Key</c> header against the <c>API_KEY</c> setting. With no key
/// configured every protected request is refused, unless <c>ALLOW_ANONYMOUS</c> explicitly turns the
/// check off.</summary>
public static class ApiKeyGate
{
    public const string HeaderName = "X-Api-Key";
    public const string KeySetting = "API_KEY";
    public const string AllowAnonymousSetting = "ALLOW_ANONYMOUS";

    public static IApplicationBuilder UseApiKeyGate(this WebApplication app)
    {
        if (app.Configuration.GetValue<bool>(AllowAnonymousSetting))
        {
            app.Logger.LogWarning("{Setting} is on: anyone can call this service", AllowAnonymousSetting);
            return app;
        }

        var key = app.Configuration[KeySetting];
        if (string.IsNullOrWhiteSpace(key))
        {
            app.Logger.LogError("{Setting} is not set: every request except /healthz will be refused", KeySetting);
            key = null;
        }
        var expected = key is null ? null : Hash(key);

        return app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<RequiresApiKey>() is null)
            {
                await next(context);
                return;
            }

            if (expected is null)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsync("The service has no API key configured");
                return;
            }

            // Comparing fixed-length hashes keeps the key's length from showing in the timing too.
            var provided = context.Request.Headers[HeaderName].ToString();
            if (!CryptographicOperations.FixedTimeEquals(Hash(provided), expected))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("Missing or invalid API key");
                return;
            }

            await next(context);
        });
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
