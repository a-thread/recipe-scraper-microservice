using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using RecipeScraper.Presentation.Security;

namespace RecipeScraper.Tests;

public class ApiSecurityTests
{
    private const string Key = "test-key";

    private static WebApplicationFactory<Program> App(params (string Name, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            // Set explicitly so the machine's environment variables can't change the outcome.
            host.UseSetting(ApiKeyGate.KeySetting, "");
            host.UseSetting(ApiKeyGate.AllowAnonymousSetting, "false");
            foreach (var (name, value) in settings) host.UseSetting(name, value);
        });

    // Each request is one the endpoint itself answers with 400, so nothing is fetched or parsed.
    private static HttpRequestMessage Request(string method, string path, string? key)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = new MultipartFormDataContent { { new StringContent("x"), "field" } };
        if (key is not null) request.Headers.Add(ApiKeyGate.HeaderName, key);
        return request;
    }

    [Theory]
    [InlineData("GET", "/")]
    [InlineData("POST", "/import/images")]
    [InlineData("POST", "/import/pdf/bulk")]
    public async Task RequiresTheConfiguredKey(string method, string path)
    {
        await using var app = App((ApiKeyGate.KeySetting, Key));
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request(method, path, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request(method, path, "wrong"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Request(method, path, Key))).StatusCode);
    }

    [Theory]
    [InlineData("GET", "/")]
    [InlineData("POST", "/import/images")]
    [InlineData("POST", "/import/pdf/bulk")]
    public async Task RefusesEverythingWhenNoKeyIsConfigured(string method, string path)
    {
        await using var app = App();
        using var client = app.CreateClient();

        var response = await client.SendAsync(Request(method, path, ""));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task AllowsAnonymousCallsOnlyWhenExplicitlyTurnedOn()
    {
        await using var app = App((ApiKeyGate.AllowAnonymousSetting, "true"));
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Request("GET", "/", null))).StatusCode);
    }

    [Fact]
    public async Task LeavesHealthCheckOpen()
    {
        await using var app = App((ApiKeyGate.KeySetting, Key));
        using var client = app.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task LimitsAuthenticatedRequestsWithoutCountingRefusedOnes()
    {
        await using var app = App((ApiKeyGate.KeySetting, Key), ("RATE_LIMIT_PER_MINUTE", "2"));
        using var client = app.CreateClient();
        async Task<HttpStatusCode> Send(string? key) => (await client.SendAsync(Request("GET", "/", key))).StatusCode;

        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, await Send("wrong"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(Key));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(Key));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Send(Key));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task DescribesTheKeyHeaderInSwagger()
    {
        await using var app = App((ApiKeyGate.KeySetting, Key));
        using var client = app.CreateClient();

        Assert.Contains(ApiKeyGate.HeaderName, await client.GetStringAsync("/swagger/v1/swagger.json"));
    }
}
