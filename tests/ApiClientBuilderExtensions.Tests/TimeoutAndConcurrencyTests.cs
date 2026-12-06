using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Polly.RateLimiting;
using Polly.Timeout;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class TimeoutAndConcurrencyTests : ApiClientTestBase
{
	[Fact]
	public async Task Slow_call_times_out()
	{
		using var provider = BuildProvider(Config(("ClientPolicy:Timeout", "00:00:00.100")), Delay(TimeSpan.FromSeconds(5)));

		await Assert.ThrowsAsync<TimeoutRejectedException>(() => GetAsync(CreateClient(provider)));
	}

	[Fact]
	public async Task Timeout_is_per_try_and_retried()
	{
		var handler = Delay(TimeSpan.FromSeconds(5), fastFromCall: 2);
		var config = Config(("ClientPolicy:Timeout", "00:00:00.100"), ("ClientPolicy:MaxRetries", "1"), ("ClientPolicy:InitialRetryDelay", "00:00:00.010"));
		using var provider = BuildProvider(config, handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(2, handler.Calls);
	}

	[Fact]
	public async Task Calls_over_max_parallelization_are_rejected()
	{
		var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
		var handler = new FakeHttpMessageHandler((_, _) => release.Task);
		using var provider = BuildProvider(Config(("ClientPolicy:MaxParallelization", "1"), ("ClientPolicy:MaxQueuingActions", "0")), handler);
		var client = CreateClient(provider);

		var first = GetAsync(client);
		await Assert.ThrowsAsync<RateLimiterRejectedException>(() => GetAsync(client));

		release.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
		Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
	}

	[Fact]
	public async Task Queued_calls_wait_for_a_free_slot()
	{
		var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
		var handler = new FakeHttpMessageHandler((_, _) => release.Task);
		using var provider = BuildProvider(Config(("ClientPolicy:MaxParallelization", "1"), ("ClientPolicy:MaxQueuingActions", "1")), handler);
		var client = CreateClient(provider);

		var first = GetAsync(client);
		var queued = GetAsync(client);
		release.SetResult(new HttpResponseMessage(HttpStatusCode.OK));

		await Task.WhenAll(first, queued);
		Assert.Equal(2, handler.Calls);
	}
}
