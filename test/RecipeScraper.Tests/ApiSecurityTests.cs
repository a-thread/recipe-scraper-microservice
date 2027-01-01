using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using RecipeScraper.Presentation.Security;

namespace RecipeScraper.Tests;

public class ApiSecurityTests
{
    private const string Key = "test-key";
    private const string ProjectUrl = "https://project.supabase.co";
    private const string Issuer = ProjectUrl + "/auth/v1";

    private static readonly ECDsaSecurityKey SigningKey = NewKey();

    private static ECDsaSecurityKey NewKey() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "test" };

    /// <summary>Stands in for the project's published key set.</summary>
    private sealed class PublishedKeys : IDocumentRetriever
    {
        public Task<string> GetDocumentAsync(string address, CancellationToken cancel)
        {
            Assert.Equal($"{Issuer}/.well-known/jwks.json", address);
            var point = SigningKey.ECDsa.ExportParameters(false).Q;
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                keys = new[]
                {
                    new
                    {
                        kty = "EC", crv = "P-256", alg = "ES256", use = "sig", kid = "test",
                        x = Base64UrlEncoder.Encode(point.X), y = Base64UrlEncoder.Encode(point.Y),
                    },
                },
            }));
        }
    }

    private static WebApplicationFactory<Program> App(params (string Name, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            // Set explicitly so the machine's environment variables can't change the outcome.
            host.UseSetting(AccessGate.RequireSetting, "false");
            host.UseSetting(AccessGate.KeySetting, "");
            host.UseSetting(SupabaseTokens.UrlSetting, "");
            host.UseSetting("RATE_LIMIT_PER_MINUTE", "60");
            foreach (var (name, value) in settings) host.UseSetting(name, value);
            host.ConfigureTestServices(services => services.PostConfigure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme,
                options => options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    $"{Issuer}/.well-known/jwks.json", new SupabaseTokens.KeySetRetriever(), new PublishedKeys())));
        });

    private static WebApplicationFactory<Program> SecuredApp(params (string Name, string Value)[] settings) =>
        App([
            (AccessGate.RequireSetting, "true"),
            (AccessGate.KeySetting, Key),
            (SupabaseTokens.UrlSetting, ProjectUrl),
            .. settings,
        ]);

    private static string Token(
        string user = "user-1", string issuer = Issuer, string audience = "authenticated",
        string role = "authenticated", bool anonymous = false, int expiresInMinutes = 60,
        SecurityKey? signingKey = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = DateTime.UtcNow.AddHours(-2),
            IssuedAt = DateTime.UtcNow.AddHours(-2),
            Expires = DateTime.UtcNow.AddMinutes(expiresInMinutes),
            Claims = new Dictionary<string, object> { ["sub"] = user, ["role"] = role, ["is_anonymous"] = anonymous },
            SigningCredentials = new SigningCredentials(signingKey ?? SigningKey, SecurityAlgorithms.EcdsaSha256),
        });

    // Each request is one the endpoint itself answers with 400, so nothing is fetched or parsed.
    private static async Task<HttpStatusCode> Send(
        HttpClient client, string method = "GET", string path = "/", string? key = null, string? token = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = new MultipartFormDataContent { { new StringContent("x"), "field" } };
        if (key is not null) request.Headers.Add(AccessGate.HeaderName, key);
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        return (await client.SendAsync(request)).StatusCode;
    }

    [Theory]
    [InlineData("GET", "/")]
    [InlineData("POST", "/import/images")]
    [InlineData("POST", "/import/pdf/bulk")]
    public async Task AdmitsTheApiKeyOrASignedInUser(string method, string path)
    {
        await using var app = SecuredApp();
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, await Send(client, method, path));
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(client, method, path, key: "wrong"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(client, method, path, key: Key));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(client, method, path, token: Token()));
    }

    [Fact]
    public async Task RefusesTokensThatAreNotFromASignedInUserOfTheProject()
    {
        await using var app = SecuredApp();
        using var client = app.CreateClient();
        string[] tokens =
        [
            "not-a-token",
            Token(signingKey: NewKey()),
            Token(issuer: "https://other.supabase.co/auth/v1"),
            Token(audience: "other"),
            Token(expiresInMinutes: -30),
            // The project's public anon key is a token too, with this role.
            Token(role: "anon"),
            Token(anonymous: true),
        ];

        foreach (var token in tokens)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await Send(client, token: token));
        }
    }

    [Theory]
    [InlineData("GET", "/")]
    [InlineData("POST", "/import/images")]
    [InlineData("POST", "/import/pdf/bulk")]
    public async Task LeavesAuthenticationOffUnlessItIsRequired(string method, string path)
    {
        await using var app = App((AccessGate.KeySetting, Key), (SupabaseTokens.UrlSetting, ProjectUrl));
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.BadRequest, await Send(client, method, path));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(client, method, path, token: Token()));
    }

    [Fact]
    public async Task RefusesEverythingWhenRequiredButNothingIsConfigured()
    {
        await using var app = App((AccessGate.RequireSetting, "true"));
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Send(client, key: "", token: Token()));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task LimitsEachCallerSeparatelyWithoutCountingRefusedRequests()
    {
        await using var app = SecuredApp(("RATE_LIMIT_PER_MINUTE", "1"));
        using var client = app.CreateClient();

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Unauthorized, await Send(client, key: "wrong"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(client, token: Token("user-1")));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Send(client, token: Token("user-1")));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(client, token: Token("user-2")));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(client, key: Key));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Send(client, key: Key));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task AllowsABrowserToSendTheTokenFromAnotherOrigin()
    {
        await using var app = SecuredApp();
        using var client = app.CreateClient();
        var preflight = new HttpRequestMessage(HttpMethod.Options, "/import/images");
        preflight.Headers.Add("Origin", "https://purlieus.dev");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization");

        var response = await client.SendAsync(preflight);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("authorization", response.Headers.GetValues("Access-Control-Allow-Headers"));
    }

    [Fact]
    public async Task DescribesBothCredentialsInSwagger()
    {
        await using var app = SecuredApp();
        using var client = app.CreateClient();

        var swagger = await client.GetStringAsync("/swagger/v1/swagger.json");

        Assert.Contains(AccessGate.HeaderName, swagger);
        Assert.Contains("bearer", swagger);
    }
}
