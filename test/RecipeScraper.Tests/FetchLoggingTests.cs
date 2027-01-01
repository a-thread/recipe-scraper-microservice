using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RecipeScraper.Core.Abstractions;
using RecipeScraper.Infrastructure;

namespace RecipeScraper.Tests;

public class FetchLoggingTests
{
    private sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            Messages.Enqueue(state.ToString() ?? "");
            return null;
        }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue($"{formatter(state, exception)} {exception}");
        public void Dispose() { }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task DoesNotLogTheRecipeUrl(string host)
    {
        var logs = new CapturingLoggerProvider();
        await using var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddRecipeScraperInfrastructure(new ConfigurationBuilder().Build())
            .BuildServiceProvider();
        var fetcher = services.GetRequiredService<IRecipeHtmlFetcher>();

        await Assert.ThrowsAnyAsync<Exception>(() => fetcher.FetchHtmlAsync(
            new Uri($"http://{host}/private-path?token=private-query"), CancellationToken.None));

        Assert.DoesNotContain(logs.Messages, message => message.Contains("private-"));
    }
}
