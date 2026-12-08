using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ApiClientBuilderExtensions.Resilience;
using Microsoft.Extensions.Logging;
using Polly;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class DefaultPolicyEventHandlerTests
{
	private readonly ListLogger<DefaultPolicyEventHandler> _logger = new();
	private readonly FakeApiClientMetrics _metrics = new();

	private async Task<(LogLevel Level, string Message)> Handle(PolicyEvent evt, PolicyEventArgs args, string? prefix = "P")
	{
		await new DefaultPolicyEventHandler(_logger, _metrics).HandleEventAsync(evt, args, new ResilienceOptions { MetricsPrefix = prefix });
		return Assert.Single(_logger.Entries);
	}

	private static Outcome<HttpResponseMessage> Response(HttpStatusCode status, HttpRequestMessage? request) =>
		Outcome.FromResult(new HttpResponseMessage(status) { RequestMessage = request });

	private static HttpRequestMessage Get(string url) => new(HttpMethod.Get, url);

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	public async Task Blank_prefix_logs_and_records_nothing(string? prefix)
	{
		await new DefaultPolicyEventHandler(_logger, _metrics).HandleEventAsync(PolicyEvent.CircuitBroken, new PolicyEventArgs("op"), new ResilienceOptions { MetricsPrefix = prefix });

		Assert.Empty(_logger.Entries);
		Assert.Empty(_metrics.Gauges);
	}

	[Fact]
	public async Task Retry_after_a_status_is_named_by_status()
	{
		var (level, message) = await Handle(PolicyEvent.WaitRetry, new PolicyEventArgs("op", 2, Response(HttpStatusCode.TooManyRequests, null)));

		Assert.Equal(LogLevel.Warning, level);
		Assert.Contains("op (Attempt #2) due to HTTP TooManyRequests", message);
		Assert.Equal(["P.Polly.WaitRetry.TooManyRequests.RT-2"], _metrics.Gauges);
	}

	[Fact]
	public async Task Retry_after_an_exception_is_named_by_exception_type()
	{
		var (_, message) = await Handle(PolicyEvent.WaitRetry, new PolicyEventArgs("op", 1, Outcome.FromException<HttpResponseMessage>(new TimeoutException())));

		Assert.Contains("due to System.TimeoutException", message);
		Assert.Equal(["P.Polly.WaitRetry.System.TimeoutException.RT-1"], _metrics.Gauges);
	}

	[Fact]
	public async Task Circuit_broken_by_a_response_logs_its_method_and_path()
	{
		var (level, message) = await Handle(PolicyEvent.CircuitBroken, new PolicyEventArgs("op", Outcome: Response(HttpStatusCode.TooManyRequests, Get("http://localhost/orders/1"))));

		Assert.Equal(LogLevel.Error, level);
		Assert.Contains("Status: TooManyRequests", message);
		Assert.Contains("Method: GET, Path: /orders/1", message);
		Assert.Equal(["P.Polly.CircuitBroken"], _metrics.Gauges);
	}

	[Fact]
	public async Task Circuit_broken_by_an_exception_logs_its_message_and_unknown_request()
	{
		var (_, message) = await Handle(PolicyEvent.CircuitBroken, new PolicyEventArgs("op", Outcome: Outcome.FromException<HttpResponseMessage>(new HttpRequestException("refused"))));

		Assert.Contains("Exception: refused", message);
		Assert.Contains("Method: UnknownMethod, Path: UnknownPath", message);
	}

	[Fact]
	public async Task Response_without_request_logs_unknown_method_and_path()
	{
		var (_, message) = await Handle(PolicyEvent.CircuitBroken, new PolicyEventArgs("op", Outcome: Response(HttpStatusCode.TooManyRequests, null)));

		Assert.Contains("Method: UnknownMethod, Path: UnknownPath", message);
	}

	[Fact]
	public async Task Request_without_uri_logs_its_method_and_unknown_path()
	{
		var (_, message) = await Handle(PolicyEvent.CircuitBroken, new PolicyEventArgs("op", Outcome: Response(HttpStatusCode.TooManyRequests, new HttpRequestMessage { Method = HttpMethod.Post })));

		Assert.Contains("Method: POST, Path: UnknownPath", message);
	}

	[Fact]
	public async Task Missing_operation_key_logs_unknown_operation()
	{
		var (_, message) = await Handle(PolicyEvent.Timeout, new PolicyEventArgs(null));

		Assert.Contains("Operation UnknownOperation timed out", message);
	}

	[Fact]
	public async Task Circuit_closed_with_outcome_logs_information()
	{
		var (level, message) = await Handle(PolicyEvent.CircuitClosed, new PolicyEventArgs("op", Outcome: Response(HttpStatusCode.OK, Get("http://localhost/a"))));

		Assert.Equal(LogLevel.Information, level);
		Assert.Contains("Status: OK, Method: GET, Path: /a", message);
		Assert.Equal(["P.Polly.CircuitClosed"], _metrics.Gauges);
	}

	[Fact]
	public async Task Circuit_closed_with_exception_outcome_logs_unknown_status()
	{
		var (_, message) = await Handle(PolicyEvent.CircuitClosed, new PolicyEventArgs("op", Outcome: Outcome.FromException<HttpResponseMessage>(new TimeoutException())));

		Assert.Contains("Status: UnknownStatus", message);
	}

	[Fact]
	public async Task Circuit_closed_without_outcome_logs_a_warning()
	{
		var (level, message) = await Handle(PolicyEvent.CircuitClosed, new PolicyEventArgs("op"));

		Assert.Equal(LogLevel.Warning, level);
		Assert.Contains("no result was available", message);
		Assert.Equal(["P.Polly.CircuitClosed"], _metrics.Gauges);
	}

	[Theory]
	[InlineData(PolicyEvent.CircuitHalfOpen, LogLevel.Information, "Half-Open")]
	[InlineData(PolicyEvent.Timeout, LogLevel.Warning, "Operation op timed out")]
	[InlineData(PolicyEvent.BulkheadRejected, LogLevel.Warning, "Operation op was rejected")]
	[InlineData((PolicyEvent) 99, LogLevel.Error, "Unhandled event type")]
	public async Task Other_events_log_and_record_a_gauge(PolicyEvent evt, LogLevel expectedLevel, string expectedText)
	{
		var (level, message) = await Handle(evt, new PolicyEventArgs("op"));

		Assert.Equal(expectedLevel, level);
		Assert.Contains(expectedText, message);
		Assert.Equal([$"P.Polly.{evt}"], _metrics.Gauges);
	}
}

internal sealed class ListLogger<T> : ILogger<T>
{
	public List<(LogLevel Level, string Message)> Entries { get; } = [];

	public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
	public bool IsEnabled(LogLevel logLevel) => true;

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
		Entries.Add((logLevel, formatter(state, exception)));
}
