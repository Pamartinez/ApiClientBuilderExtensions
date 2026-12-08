using System.Net.Http;
using System.Net;
using System.Threading.Tasks;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class RetryTests : ApiClientTestBase
{
	private static (string, string)[] Policy(int maxRetries) =>
	[
		("Resilience:Retry:MaxRetryAttempts", maxRetries.ToString()),
		("Resilience:Retry:Delay", "00:00:00.010")
	];

	[Fact]
	public async Task Rate_limited_responses_are_retried_up_to_max_retries()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(Policy(3)), handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
		Assert.Equal(4, handler.Calls);
	}

	[Fact]
	public async Task Retry_stops_at_first_success()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
		using var provider = BuildProvider(Config(Policy(5)), handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(3, handler.Calls);
	}

	[Fact]
	public async Task Other_failures_are_not_retried_by_default()
	{
		var handler = Respond(HttpStatusCode.ServiceUnavailable);
		using var provider = BuildProvider(Config(Policy(3)), handler);

		await GetAsync(CreateClient(provider));

		Assert.Equal(1, handler.Calls);
	}

	[Fact]
	public async Task Custom_predicate_replaces_429_check()
	{
		var handler = Respond(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
		using var provider = BuildProvider(Config(Policy(3)), handler, rateLimitedResponsePredicate: r => r.StatusCode == HttpStatusCode.ServiceUnavailable);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(2, handler.Calls);
	}

	[Fact]
	public async Task No_retry_object_disables_retries()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(("Resilience:Timeout:Timeout", "00:00:05")), handler);

		await GetAsync(CreateClient(provider));

		Assert.Equal(1, handler.Calls);
	}

	[Fact]
	public async Task Network_errors_are_not_retried()
	{
		var handler = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("refused"));
		using var provider = BuildProvider(Config(Policy(3)), handler);

		await Assert.ThrowsAsync<HttpRequestException>(() => GetAsync(CreateClient(provider)));

		Assert.Equal(1, handler.Calls);
	}

	[Fact]
	public async Task Success_is_not_retried()
	{
		var handler = Respond(HttpStatusCode.OK);
		using var provider = BuildProvider(Config(Policy(3)), handler);

		await GetAsync(CreateClient(provider));

		Assert.Equal(1, handler.Calls);
	}

	[Fact]
	public async Task Enabled_false_turns_retries_off()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config([.. Policy(3), ("Resilience:Retry:Enabled", "false")]), handler);

		await GetAsync(CreateClient(provider));

		Assert.Equal(1, handler.Calls);
	}

	[Fact]
	public async Task Every_strategy_together_lets_a_good_call_through_once()
	{
		var handler = Respond(HttpStatusCode.OK);
		var config = Config([.. Policy(3),
			("Resilience:CircuitBreaker:FailureRatio", "0.5"), ("Resilience:Timeout:Timeout", "00:00:05"),
			("Resilience:ConcurrencyLimiter:PermitLimit", "2"), ("Resilience:ConcurrencyLimiter:QueueLimit", "1")]);
		using var provider = BuildProvider(config, handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(1, handler.Calls);
	}
}
