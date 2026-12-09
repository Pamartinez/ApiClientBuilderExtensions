using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HttpClient.API.Extensions.Resilience;
using HttpClient.API.Extensions.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Xunit;

namespace HttpClient.API.Extensions.Tests.QA;

// Expectations a caller would reasonably have. A failing test here is a finding.
public class EdgeCaseTests : ApiClientTestBase
{
	private static readonly (string, string)[] Retry3 =
	[
		("Resilience:Retry:MaxRetryAttempts", "3"),
		("Resilience:Retry:Delay", "00:00:00.010")
	];

	// ---------- Registration combinations ----------

	[Fact]
	public void Builder_AddApiClient_called_twice_on_same_client_is_refused()
	{
		var builder = new ServiceCollection().AddHttpClient(ClientName).AddApiClient(Config(Retry3));

		var ex = Assert.Throws<InvalidOperationException>(() => builder.AddApiClient(Config(Retry3)));
		Assert.Contains($"'{ClientName}'", ex.Message);
	}

	[Fact]
	public void ServiceCollection_AddApiClient_called_twice_for_same_typed_client_is_refused()
	{
		var services = new ServiceCollection();
		services.AddApiClient<IQaClient, QaClient>(Config(Retry3));

		Assert.Throws<InvalidOperationException>(() => services.AddApiClient<IQaClient, QaClient>(Config(Retry3)));
	}

	[Fact]
	public void One_call_form_then_chained_AddApiClient_is_refused()
	{
		var services = new ServiceCollection();

		Assert.Throws<InvalidOperationException>(() => services.AddApiClient<IQaClient, QaClient>(Config(Retry3)).AddApiClient(Config(Retry3)));
	}

	[Fact]
	public async Task Different_clients_in_one_collection_are_allowed()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddHttpClient("a").ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.OK)).AddApiClient(Config(Retry3));
		services.AddHttpClient("b").ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.OK)).AddApiClient(Config(Retry3));
		using var provider = services.BuildServiceProvider();

		var response = await GetAsync(provider.GetRequiredService<IHttpClientFactory>().CreateClient("b"));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}

	[Fact]
	public async Task Metrics_registered_after_AddApiClient_still_emit_metrics()
	{
		var metrics = new FakeApiClientMetrics();
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.OK))
			.AddApiClient(Config([.. Retry3, ("Resilience:MetricsPrefix", "Qa")]));
		services.AddSingleton<IApiClientMetrics>(metrics);
		using var provider = services.BuildServiceProvider();

		await GetAsync(CreateClient(provider));

		Assert.NotEmpty(metrics.Gauges);
	}

	[Fact]
	public async Task Two_clients_have_independent_circuits()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		var breakAfterTwo = Config(("Resilience:CircuitBreaker:FailureRatio", "1"), ("Resilience:CircuitBreaker:MinimumThroughput", "2"), ("Resilience:CircuitBreaker:BreakDuration", "00:00:05"));
		services.AddHttpClient("a").ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.TooManyRequests)).AddApiClient(breakAfterTwo);
		services.AddHttpClient("b").ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.OK)).AddApiClient(breakAfterTwo);
		using var provider = services.BuildServiceProvider();
		var factory = provider.GetRequiredService<IHttpClientFactory>();

		await GetAsync(factory.CreateClient("a"));
		await GetAsync(factory.CreateClient("a"));
		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(factory.CreateClient("a")));

		Assert.Equal(HttpStatusCode.OK, (await GetAsync(factory.CreateClient("b"))).StatusCode);
	}

	[Fact]
	public async Task Circuit_state_survives_handler_rotation()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		var handler = Respond(HttpStatusCode.TooManyRequests);
		services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => handler)
			.SetHandlerLifetime(TimeSpan.FromSeconds(1))
			.AddApiClient(Config(("Resilience:CircuitBreaker:FailureRatio", "1"), ("Resilience:CircuitBreaker:MinimumThroughput", "2"), ("Resilience:CircuitBreaker:BreakDuration", "00:00:10")));
		using var provider = services.BuildServiceProvider();

		await GetAsync(CreateClient(provider));
		await GetAsync(CreateClient(provider));
		await Task.Delay(1500);

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(CreateClient(provider)));
	}

	// ---------- Bad or extreme configuration ----------

	[Theory]
	[InlineData("Resilience:Timeout:Timeout", "00:00:00.001")]
	[InlineData("Resilience:Timeout:Timeout", "-00:00:01")]
	[InlineData("Resilience:Timeout:Timeout", "2.00:00:00")]
	[InlineData("Resilience:Retry:MaxRetryAttempts", "0")]
	[InlineData("Resilience:Retry:MaxRetryAttempts", "-1")]
	[InlineData("Resilience:Retry:Delay", "-00:00:01")]
	[InlineData("Resilience:Retry:Delay", "2.00:00:00")]
	[InlineData("Resilience:Retry:Enabled", "yes")]
	[InlineData("Resilience:CircuitBreaker:FailureRatio", "-0.5")]
	[InlineData("Resilience:CircuitBreaker:FailureRatio", "1.5")]
	[InlineData("Resilience:CircuitBreaker:FailureRatio", "NaN")]
	[InlineData("Resilience:CircuitBreaker:MinimumThroughput", "1")]
	[InlineData("Resilience:CircuitBreaker:SamplingDuration", "00:00:00.100")]
	[InlineData("Resilience:CircuitBreaker:SamplingDuration", "2.00:00:00")]
	[InlineData("Resilience:CircuitBreaker:BreakDuration", "00:00:00.100")]
	[InlineData("Resilience:CircuitBreaker:BreakDuration", "2.00:00:00")]
	[InlineData("Resilience:ConcurrencyLimiter:PermitLimit", "0")]
	[InlineData("Resilience:ConcurrencyLimiter:QueueLimit", "-3")]
	public async Task Out_of_range_policy_values_fail_with_clear_error_at_startup(string key, string value)
	{
		var settings = new[] { (key, value) };

		// Reasonable expectation: a bad setting is rejected when AddApiClient reads it, not on the first HTTP call.
		var ex = Record.Exception(() => BuildProvider(Config(settings), Respond(HttpStatusCode.OK)));
		if (ex == null)
		{
			using var provider = BuildProvider(Config(settings), Respond(HttpStatusCode.OK));
			var callError = await Record.ExceptionAsync(() => GetAsync(CreateClient(provider)));
			Assert.Fail($"Accepted at registration; first call threw {callError?.GetType().Name}: {callError?.Message}");
		}
	}

	[Theory]
	[InlineData("Resilience:Retry:MaxRetryAttempts", "abc")]
	[InlineData("Client:Timeout", "soon")]
	public void Unparseable_values_fail_at_registration(string key, string value) =>
		Assert.ThrowsAny<Exception>(() => BuildProvider(Config((key, value)), Respond(HttpStatusCode.OK)));

	[Theory]
	[InlineData("api/v1/")]
	[InlineData("not a url")]
	public void Invalid_base_url_fails_at_registration(string baseUrl)
	{
		var ex = Record.Exception(() => BuildProvider(Config(("Client:BaseUrl", baseUrl)), Respond(HttpStatusCode.OK)));
		Assert.True(ex != null, "Invalid BaseUrl was accepted at registration; it only throws when the client is created");
	}

	[Fact]
	public void Negative_client_timeout_fails_at_registration()
	{
		var ex = Record.Exception(() => BuildProvider(Config(("Client:Timeout", "-00:00:05")), Respond(HttpStatusCode.OK)));
		Assert.True(ex != null, "Negative Client:Timeout was accepted at registration; it only throws when the client is created");
	}

	[Fact]
	public async Task Huge_max_retries_with_long_delay_is_bounded_by_HttpClient_timeout()
	{
		var config = Config(("Resilience:Retry:MaxRetryAttempts", int.MaxValue.ToString()), ("Resilience:Retry:Delay", "00:00:00.010"),
			("Client:Timeout", "00:00:00.500"));
		using var provider = BuildProvider(config, Respond(HttpStatusCode.TooManyRequests));

		var ex = await Record.ExceptionAsync(() => GetAsync(CreateClient(provider)));

		Assert.IsAssignableFrom<OperationCanceledException>(ex);
	}

	[Fact]
	public void Resilience_section_with_only_metrics_prefix_adds_nothing()
	{
		using var provider = BuildProvider(Config(("Resilience:MetricsPrefix", "Qa")), Respond(HttpStatusCode.OK));
		Assert.NotNull(CreateClient(provider));
	}

	// ---------- Runtime behaviour ----------

	[Fact]
	public async Task Post_with_non_seekable_stream_body_is_retried_with_its_body()
	{
		var lengths = new System.Collections.Concurrent.ConcurrentQueue<long?>();
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddHttpClient(ClientName)
			.ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.TooManyRequests))
			.AddApiClient(Config(Retry3))
			.AddHttpMessageHandler(() => new BodyCapturingHandler(lengths.Enqueue));
		using var provider = services.BuildServiceProvider();

		var content = new StreamContent(new NonSeekableStream([1, 2, 3, 4, 5]));
		var ex = await Record.ExceptionAsync(() => CreateClient(provider).PostAsync("http://localhost/x", content));

		Assert.Null(ex);
		Assert.All(lengths, l => Assert.Equal(5, l));
	}

	[Fact]
	public async Task Event_handler_that_throws_does_not_break_the_call()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IPolicyEventHandler, ThrowingEventHandler>();
		services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.OK))
			.AddApiClient(Config(Retry3));
		using var provider = services.BuildServiceProvider();

		var ex = await Record.ExceptionAsync(() => GetAsync(CreateClient(provider)));

		Assert.Null(ex);
	}

	[Fact]
	public async Task Circuit_breaker_toggle_that_throws_does_not_break_the_call()
	{
		var config = Config(("Resilience:CircuitBreaker:BreakDuration", "00:00:05"));
		using var provider = BuildProvider(config, Respond(HttpStatusCode.OK), circuitBreakerEnabled: _ => throw new InvalidOperationException("toggle service down"));

		var ex = await Record.ExceptionAsync(() => GetAsync(CreateClient(provider)));

		Assert.Null(ex);
	}

	[Fact]
	public async Task Caller_cancellation_is_not_retried()
	{
		var handler = Delay(TimeSpan.FromSeconds(5));
		using var provider = BuildProvider(Config([.. Retry3, ("Resilience:Timeout:Timeout", "00:00:10")]), handler);
		using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateClient(provider).GetAsync("http://localhost/x", cts.Token));
		Assert.Equal(1, handler.Calls);
	}

	[Fact]
	public async Task Retry_after_header_is_respected()
	{
		var times = new System.Collections.Concurrent.ConcurrentQueue<DateTime>();
		var handler = new FakeHttpMessageHandler((call, _) =>
		{
			times.Enqueue(DateTime.UtcNow);
			var r = new HttpResponseMessage(call == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
			if (call == 1) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
			return Task.FromResult(r);
		});
		using var provider = BuildProvider(Config(Retry3), handler);

		await GetAsync(CreateClient(provider));

		var t = times.ToArray();
		Assert.True(t[1] - t[0] >= TimeSpan.FromMilliseconds(900), $"Retried after {(t[1] - t[0]).TotalMilliseconds:F0}ms, ignoring Retry-After: 1s");
	}

	[Fact]
	public void Retry_after_handles_date_past_date_cap_and_missing_header()
	{
		static HttpResponseMessage With(System.Net.Http.Headers.RetryConditionHeaderValue? value)
		{
			var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
			r.Headers.RetryAfter = value;
			return r;
		}

		var fromDate = IHttpClientBuilderExtensions.GetRetryAfter(With(new(DateTimeOffset.UtcNow.AddSeconds(30))));
		Assert.InRange(fromDate!.Value, TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(31));
		Assert.Equal(TimeSpan.Zero, IHttpClientBuilderExtensions.GetRetryAfter(With(new(DateTimeOffset.UtcNow.AddMinutes(-5)))));
		Assert.Equal(TimeSpan.FromDays(1), IHttpClientBuilderExtensions.GetRetryAfter(With(new(TimeSpan.FromDays(3)))));
		Assert.Null(IHttpClientBuilderExtensions.GetRetryAfter(With(null)));
		Assert.Null(IHttpClientBuilderExtensions.GetRetryAfter(null));
	}

	[Fact]
	public async Task Response_logging_on_streamed_large_body_does_not_buffer_when_disabled()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddHttpClient(ClientName)
			.ConfigurePrimaryHttpMessageHandler(() => new FakeHttpMessageHandler((_, _) =>
				Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekableStream(new byte[1024])) })))
			.AddResponseLogging<EdgeCaseTests>();
		using var provider = services.BuildServiceProvider();

		var response = await CreateClient(provider).GetAsync("http://localhost/x", HttpCompletionOption.ResponseHeadersRead);

		Assert.Equal(1024, (await response.Content.ReadAsByteArrayAsync()).Length);
	}

	[Fact]
	public async Task Response_logging_before_AddApiClient_logs_once_after_retries()
	{
		var logged = 0;
		var services = new ServiceCollection();
		services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(new CountingProvider(() => Interlocked.Increment(ref logged))));
		services.AddHttpClient(ClientName)
			.ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK))
			.AddResponseLogging<EdgeCaseTests>()
			.AddApiClient(Config(Retry3));
		using var provider = services.BuildServiceProvider();

		await GetAsync(CreateClient(provider));

		Assert.Equal(1, logged);
	}

	[Fact]
	public async Task Concurrency_limiter_is_shared_across_client_instances()
	{
		var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
		using var provider = BuildProvider(Config(("Resilience:ConcurrencyLimiter:PermitLimit", "1")), new FakeHttpMessageHandler((_, _) => release.Task));

		var first = GetAsync(CreateClient(provider));
		var ex = await Record.ExceptionAsync(() => GetAsync(CreateClient(provider)));
		release.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
		await first;

		Assert.NotNull(ex);
	}

	// ---------- Helpers ----------

	public interface IQaClient { System.Net.Http.HttpClient Http { get; } }
	public sealed class QaClient(System.Net.Http.HttpClient http) : IQaClient { public System.Net.Http.HttpClient Http { get; } = http; }

	private sealed class ThrowingEventHandler : IPolicyEventHandler
	{
		public ValueTask HandleEventAsync(PolicyEvent evt, PolicyEventArgs args, ResilienceOptions options) => throw new InvalidOperationException("metrics backend down");
	}

	private sealed class BodyCapturingHandler(Action<long?> capture) : DelegatingHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			capture(request.Content == null ? null : (await request.Content.ReadAsByteArrayAsync(cancellationToken)).Length);
			return await base.SendAsync(request, cancellationToken);
		}
	}

	private sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
	{
		public override bool CanSeek => false;
		public override long Position { get => base.Position; set => throw new NotSupportedException(); }
		public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
		public override long Length => throw new NotSupportedException();
	}

	private sealed class CountingProvider(Action onRequestLog) : Microsoft.Extensions.Logging.ILoggerProvider
	{
		public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Counting(onRequestLog);
		public void Dispose() { }

		private sealed class Counting(Action onRequestLog) : Microsoft.Extensions.Logging.ILogger
		{
			public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
			public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
			public void Log<TState>(Microsoft.Extensions.Logging.LogLevel l, Microsoft.Extensions.Logging.EventId e, TState s, Exception? ex, Func<TState, Exception?, string> f)
			{
				if (f(s, ex).StartsWith("Request: ", StringComparison.Ordinal)) onRequestLog();
			}
		}
	}
}

