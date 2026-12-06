using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Polly.CircuitBreaker;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class CircuitBreakerTests : ApiClientTestBase
{
	private static readonly (string, string)[] BreakAfterTwo =
	[
		("ClientPolicy:InitialRetryDelay", "00:00:05"),
		("ClientPolicy:ExceptionsAllowedBeforeBreaking", "2")
	];

	private static async Task FailTwice(HttpClient client)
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
		var config = Config(("ClientPolicy:InitialRetryDelay", "00:00:00.300"), ("ClientPolicy:MaxRetries", "4"), ("ClientPolicy:ExceptionsAllowedBeforeBreaking", "2"));
		using var provider = BuildProvider(config, handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(3, handler.Calls);
	}
}
