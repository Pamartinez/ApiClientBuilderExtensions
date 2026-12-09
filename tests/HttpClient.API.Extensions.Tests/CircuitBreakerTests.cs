using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Polly.CircuitBreaker;
using Xunit;

namespace HttpClient.API.Extensions.Tests;

public class CircuitBreakerTests : ApiClientTestBase
{
	private static readonly (string, string)[] BreakAfterTwo =
	[
		("Resilience:CircuitBreaker:FailureRatio", "1"),
		("Resilience:CircuitBreaker:MinimumThroughput", "2"),
		("Resilience:CircuitBreaker:BreakDuration", "00:00:05")
	];

	private static async Task FailTwice(System.Net.Http.HttpClient client)
	{
		await GetAsync(client);
		await GetAsync(client);
	}

	[Fact]
	public async Task Circuit_opens_after_allowed_failures()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(BreakAfterTwo), handler);
		var client = CreateClient(provider);

		await FailTwice(client);

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
		Assert.Equal(2, handler.Calls);
	}

	[Fact]
	public async Task Circuit_state_is_shared_between_clients_with_the_same_name()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(BreakAfterTwo), handler);

		await FailTwice(CreateClient(provider));

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(CreateClient(provider)));
	}

	[Fact]
	public async Task Network_errors_count_towards_breaking()
	{
		var handler = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("down"));
		using var provider = BuildProvider(Config(BreakAfterTwo), handler);
		var client = CreateClient(provider);

		await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(client));
		await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(client));

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
	}

	[Fact]
	public async Task Disabled_toggle_never_opens_the_circuit()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(BreakAfterTwo), handler, circuitBreakerEnabled: _ => false);
		var client = CreateClient(provider);

		await FailTwice(client);
		await GetAsync(client);

		Assert.Equal(3, handler.Calls);
	}

	[Fact]
	public async Task Disabling_the_toggle_bypasses_an_open_circuit()
	{
		bool enabled = true;
		var handler = Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
		using var provider = BuildProvider(Config(BreakAfterTwo), handler, circuitBreakerEnabled: _ => enabled);
		var client = CreateClient(provider);

		await FailTwice(client);
		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));

		enabled = false;
		var response = await GetAsync(client);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}

	[Fact]
	public async Task Retries_wait_out_an_open_circuit()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
		var config = Config(("Resilience:Retry:Delay", "00:00:00.300"), ("Resilience:Retry:BackoffType", "Exponential"), ("Resilience:Retry:MaxRetryAttempts", "4"), ("Resilience:CircuitBreaker:FailureRatio", "1"), ("Resilience:CircuitBreaker:MinimumThroughput", "2"), ("Resilience:CircuitBreaker:BreakDuration", "00:00:00.500"));
		using var provider = BuildProvider(config, handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(3, handler.Calls);
	}

	private static readonly HttpStatusCode[] HalfFailing =
		[HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.OK];

	private static async Task CallFourTimes(System.Net.Http.HttpClient client)
	{
		for (int i = 0; i < 4; i++) await GetAsync(client);
	}

	[Fact]
	public async Task Failure_ratio_opens_the_circuit_when_only_part_of_the_calls_fail()
	{
		var handler = Respond(HalfFailing);
		var config = Config(("Resilience:CircuitBreaker:FailureRatio", "0.5"), ("Resilience:CircuitBreaker:MinimumThroughput", "4"), ("Resilience:CircuitBreaker:BreakDuration", "00:00:05"));
		using var provider = BuildProvider(config, handler);
		var client = CreateClient(provider);

		await CallFourTimes(client);

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
		Assert.Equal(4, handler.Calls);
	}

	[Fact]
	public async Task Default_failure_ratio_keeps_the_circuit_closed_when_some_calls_succeed()
	{
		var handler = Respond(HalfFailing);
		var config = Config(("Resilience:CircuitBreaker:FailureRatio", "1"), ("Resilience:CircuitBreaker:MinimumThroughput", "4"), ("Resilience:CircuitBreaker:BreakDuration", "00:00:05"));
		using var provider = BuildProvider(config, handler);
		var client = CreateClient(provider);

		await CallFourTimes(client);
		var response = await GetAsync(client);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(5, handler.Calls);
	}

	[Fact]
	public async Task Break_duration_overrides_the_initial_retry_delay()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
		using var provider = BuildProvider(Config([.. BreakAfterTwo, ("Resilience:CircuitBreaker:BreakDuration", "00:00:00.500")]), handler);
		var client = CreateClient(provider);

		await FailTwice(client);
		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
		await Task.Delay(TimeSpan.FromMilliseconds(800));
		var response = await GetAsync(client);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}

	[Fact]
	public async Task Server_errors_do_not_count_towards_breaking()
	{
		var handler = Respond(HttpStatusCode.InternalServerError);
		using var provider = BuildProvider(Config(BreakAfterTwo), handler);
		var client = CreateClient(provider);

		await FailTwice(client);
		await GetAsync(client);

		Assert.Equal(3, handler.Calls);
	}

	[Fact]
	public async Task Exceptions_other_than_network_errors_do_not_count_towards_breaking()
	{
		var handler = new FakeHttpMessageHandler((_, _) => throw new InvalidOperationException("bug"));
		using var provider = BuildProvider(Config(BreakAfterTwo), handler);
		var client = CreateClient(provider);

		for (int i = 0; i < 3; i++) await Assert.ThrowsAsync<InvalidOperationException>(() => GetAsync(client));

		Assert.Equal(3, handler.Calls);
	}

	[Fact]
	public async Task Custom_predicate_also_drives_the_breaker()
	{
		var handler = Respond(HttpStatusCode.ServiceUnavailable);
		using var provider = BuildProvider(Config(BreakAfterTwo), handler, rateLimitedResponsePredicate: r => r.StatusCode == HttpStatusCode.ServiceUnavailable);
		var client = CreateClient(provider);

		await FailTwice(client);

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
	}

	[Fact]
	public async Task Custom_predicate_stops_429_from_counting()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(BreakAfterTwo), handler, rateLimitedResponsePredicate: r => r.StatusCode == HttpStatusCode.ServiceUnavailable);
		var client = CreateClient(provider);

		await FailTwice(client);
		await GetAsync(client);

		Assert.Equal(3, handler.Calls);
	}

	[Fact]
	public async Task Enabled_toggle_keeps_the_breaker_active()
	{
		using var provider = BuildProvider(Config(BreakAfterTwo), Respond(HttpStatusCode.TooManyRequests), circuitBreakerEnabled: _ => true);
		var client = CreateClient(provider);

		await FailTwice(client);

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
	}

	[Fact]
	public async Task Toggle_has_no_effect_without_a_breaker()
	{
		bool asked = false;
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(("Resilience:Timeout:Timeout", "00:00:05")), handler, circuitBreakerEnabled: _ => asked = true);

		await GetAsync(CreateClient(provider));

		Assert.False(asked);
	}

	[Fact]
	public async Task Circuit_half_opens_after_the_break_and_closes_on_success()
	{
		var metrics = new FakeApiClientMetrics();
		var config = Config(("Resilience:MetricsPrefix", "Test"), ("Resilience:CircuitBreaker:FailureRatio", "1"),
			("Resilience:CircuitBreaker:MinimumThroughput", "2"), ("Resilience:CircuitBreaker:BreakDuration", "00:00:00.500"));
		using var provider = BuildProvider(config, Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK), metrics);
		var client = CreateClient(provider);

		await FailTwice(client);
		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
		await Task.Delay(TimeSpan.FromMilliseconds(700));
		var response = await GetAsync(client);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(["Test.Polly.CircuitBroken", "Test.Polly.CircuitHalfOpen", "Test.Polly.CircuitClosed"], metrics.Gauges);
	}

	[Fact]
	public async Task Failed_trial_call_opens_the_circuit_again()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		var config = Config(("Resilience:CircuitBreaker:FailureRatio", "1"), ("Resilience:CircuitBreaker:MinimumThroughput", "2"), ("Resilience:CircuitBreaker:BreakDuration", "00:00:00.500"));
		using var provider = BuildProvider(config, handler);
		var client = CreateClient(provider);

		await FailTwice(client);
		await Task.Delay(TimeSpan.FromMilliseconds(700));
		await GetAsync(client);

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));
		Assert.Equal(3, handler.Calls);
	}
}
