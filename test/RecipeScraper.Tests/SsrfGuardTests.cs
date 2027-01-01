using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RecipeScraper.Core.Abstractions;
using RecipeScraper.Core.Security;
using RecipeScraper.Infrastructure;
using RecipeScraper.Infrastructure.Fetching;

namespace RecipeScraper.Tests;

public class SsrfGuardTests
{
    [Theory]
    [InlineData("http://localhost/recipe")]
    [InlineData("http://127.0.0.1/recipe")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://10.0.0.5/recipe")]
    [InlineData("http://192.168.1.1/recipe")]
    [InlineData("http://internal.local/recipe")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://localhost./recipe")]
    [InlineData("http://app.localhost/recipe")]
    [InlineData("http://metadata.google.internal./computeMetadata/v1/")]
    [InlineData("http://2130706433/recipe")]
    [InlineData("http://100.64.0.1/recipe")]
    [InlineData("http://[::1]/recipe")]
    [InlineData("http://[::]/recipe")]
    [InlineData("http://[fe80::1]/recipe")]
    [InlineData("http://[fd00:ec2::254]/latest/meta-data")]
    [InlineData("http://[::ffff:127.0.0.1]/recipe")]
    [InlineData("http://[::ffff:169.254.169.254]/latest/meta-data")]
    [InlineData("http://[64:ff9b::a9fe:a9fe]/recipe")]
    [InlineData("http://[2002:7f00:1::]/recipe")]
    public void RejectsInternalOrNonHttpTargets(string target)
    {
        Assert.True(SsrfGuard.IsBlockedTarget(new Uri(target)));
    }

    [Theory]
    [InlineData("https://example.com/recipes/pancakes")]
    [InlineData("http://cooking.example.org/recipe/1")]
    [InlineData("http://93.184.215.14/recipe")]
    [InlineData("http://[2606:4700:4700::1111]/recipe")]
    public void AllowsOrdinaryPublicUrls(string target)
    {
        Assert.False(SsrfGuard.IsBlockedTarget(new Uri(target)));
    }

    // The fetch itself, without the use case's literal-host check in front of it: this is what a
    // redirect target or a name resolving to a private address reaches.
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task FetcherRefusesToConnectToInternalAddresses(string host)
    {
        using var server = new StubHttpServer(_ => StubHttpServer.Ok("internal secret"));
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddRecipeScraperInfrastructure(new ConfigurationBuilder().Build())
            .BuildServiceProvider();
        var fetcher = services.GetRequiredService<IRecipeHtmlFetcher>();

        await Assert.ThrowsAnyAsync<Exception>(
            () => fetcher.FetchHtmlAsync(new Uri($"http://{host}:{server.Port}/"), CancellationToken.None));
        Assert.Equal(0, server.RequestCount);
    }

    // 127.0.0.1 stands in for a public site here, so the stub server can play one.
    private static SsrfSafeConnector ConnectorTrustingStub(Func<string, IPAddress> resolve) => new(
        (host, _) => Task.FromResult(new[] { resolve(host) }),
        address => !address.Equals(IPAddress.Loopback) && SsrfGuard.IsBlockedAddress(address));

    [Theory]
    [InlineData("http://10.0.0.1/admin")]
    [InlineData("http://[::1]/admin")]
    [InlineData("http://internal.example/admin")]
    public async Task RefusesARedirectToAnInternalAddress(string location)
    {
        using var server = new StubHttpServer(_ => StubHttpServer.Redirect(location));
        var connector = ConnectorTrustingStub(
            host => host == "public.example" ? IPAddress.Loopback : IPAddress.Parse("192.168.0.10"));
        using var client = new HttpClient(connector.CreateGuardedHandler());

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetStringAsync($"http://public.example:{server.Port}/"));

        Assert.IsType<BlockedAddressException>(error.InnerException);
        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public async Task ChecksTheAddressItConnectsToOnEveryConnection()
    {
        using var server = new StubHttpServer(_ => StubHttpServer.Ok("recipe"));
        var lookups = 0;
        // A rebinding name: public on the first lookup, internal from then on.
        var connector = ConnectorTrustingStub(
            _ => lookups++ == 0 ? IPAddress.Loopback : IPAddress.Parse("169.254.169.254"));
        using var client = new HttpClient(connector.CreateGuardedHandler());
        var url = $"http://rebinding.example:{server.Port}/";

        Assert.Equal("recipe", await client.GetStringAsync(url));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync(url));

        Assert.IsType<BlockedAddressException>(error.InnerException);
        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public async Task RefusesANameWithAnyInternalAddress()
    {
        var connector = new SsrfSafeConnector(
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.215.14"), IPAddress.Parse("10.0.0.1") }),
            SsrfGuard.IsBlockedAddress);
        using var client = new HttpClient(connector.CreateGuardedHandler());

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetStringAsync("http://mixed.example/"));

        Assert.IsType<BlockedAddressException>(error.InnerException);
    }
}
