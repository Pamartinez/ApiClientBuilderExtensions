using System.Net;
using System.Threading.Tasks;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class RetryTests : ApiClientTestBase
{
	private static (string, string)[] Policy(int maxRetries) =>
	[
		("ClientPolicy:MaxRetries", maxRetries.ToString()),
		("ClientPolicy:InitialRetryDelay", "00:00:00.010"),
		("ClientPolicy:ExceptionsAllowedBeforeBreaking", "100")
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
	public async Task No_initial_retry_delay_disables_retries()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(("ClientPolicy:MaxRetries", "3"), ("ClientPolicy:Timeout", "00:00:05")), handler);

		await GetAsync(CreateClient(provider));

		Assert.Equal(1, handler.Calls);
	}
}
