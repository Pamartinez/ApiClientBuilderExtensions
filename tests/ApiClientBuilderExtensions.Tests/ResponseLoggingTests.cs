using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class ResponseLoggingTests : ApiClientTestBase
{
	private static (ServiceProvider Provider, ConcurrentQueue<(LogLevel Level, string Message)> Logs) Build(
		FakeHttpMessageHandler handler, LogLevel minimumLevel, LogLevel logLevel = LogLevel.Trace)
	{
		var logs = new ConcurrentQueue<(LogLevel, string)>();
		var services = new ServiceCollection();
		services.AddLogging(b => b.SetMinimumLevel(minimumLevel).AddProvider(new CapturingLoggerProvider(logs)));
		services.AddHttpClient(ClientName)
			.ConfigurePrimaryHttpMessageHandler(() => handler)
			.AddResponseLogging<ResponseLoggingTests>(logLevel);

		return (services.BuildServiceProvider(), logs);
	}

	[Fact]
	public async Task Logs_path_status_and_body()
	{
		var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("hello") }));
		var (provider, logs) = Build(handler, LogLevel.Trace);
		using var _ = provider;

		var response = await CreateClient(provider).GetAsync("http://localhost/items?id=1");

		var (level, message) = Assert.Single(logs);
		Assert.Equal(LogLevel.Trace, level);
		Assert.StartsWith("Request: /items?id=1, Status: 202, Millis: ", message);
		Assert.EndsWith(", Response: hello", message);
		Assert.Equal("hello", await response.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Logs_at_the_configured_level()
	{
		var (provider, logs) = Build(Respond(HttpStatusCode.OK), LogLevel.Information, LogLevel.Information);
		using var _ = provider;

		await GetAsync(CreateClient(provider));

		Assert.Equal(LogLevel.Information, Assert.Single(logs).Level);
	}

	[Fact]
	public async Task Logs_nothing_when_level_is_disabled()
	{
		var (provider, logs) = Build(Respond(HttpStatusCode.OK), LogLevel.Information);
		using var _ = provider;

		await GetAsync(CreateClient(provider));

		Assert.Empty(logs);
	}

	private sealed class CapturingLoggerProvider(ConcurrentQueue<(LogLevel, string)> logs) : ILoggerProvider
	{
		public ILogger CreateLogger(string categoryName) => new CapturingLogger(logs);
		public void Dispose() { }
	}

	private sealed class CapturingLogger(ConcurrentQueue<(LogLevel, string)> logs) : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			string message = formatter(state, exception);
			if (message.StartsWith("Request: ", StringComparison.Ordinal)) logs.Enqueue((logLevel, message));
		}
	}

	[Fact]
	public async Task One_argument_constructor_logs_at_trace()
	{
		var logger = new ListLogger<ResponseLoggingTests>();
		using var invoker = new HttpMessageInvoker(new ResponseLoggingHandler<ResponseLoggingTests>(logger) { InnerHandler = Respond(HttpStatusCode.OK) });

		await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://localhost/a?b=1"), default);

		var (level, message) = Assert.Single(logger.Entries);
		Assert.Equal(LogLevel.Trace, level);
		Assert.Contains("Request: /a?b=1, Status: 200", message);
	}

	[Fact]
	public async Task Request_without_uri_is_still_logged()
	{
		var logger = new ListLogger<ResponseLoggingTests>();
		using var invoker = new HttpMessageInvoker(new ResponseLoggingHandler<ResponseLoggingTests>(logger, LogLevel.Debug) { InnerHandler = Respond(HttpStatusCode.NoContent) });

		await invoker.SendAsync(new HttpRequestMessage(), default);

		Assert.Contains("Status: 204", Assert.Single(logger.Entries).Message);
	}
}
