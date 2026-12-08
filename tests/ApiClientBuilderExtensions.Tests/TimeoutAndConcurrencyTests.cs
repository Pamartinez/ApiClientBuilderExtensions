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
		using var provider = BuildProvider(Config(("Resilience:Timeout:Timeout", "00:00:00.100")), Delay(TimeSpan.FromSeconds(5)));

		await Assert.ThrowsAsync<TimeoutRejectedException>(() => GetAsync(CreateClient(provider)));
	}

	[Fact]
	public async Task Timeout_is_per_try_and_retried()
	{
		var handler = Delay(TimeSpan.FromSeconds(5), fastFromCall: 2);
		var config = Config(("Resilience:Timeout:Timeout", "00:00:00.100"), ("Resilience:Retry:MaxRetryAttempts", "1"), ("Resilience:Retry:Delay", "00:00:00.010"));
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
		using var provider = BuildProvider(Config(("Resilience:ConcurrencyLimiter:PermitLimit", "1"), ("Resilience:ConcurrencyLimiter:QueueLimit", "0")), handler);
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
		using var provider = BuildProvider(Config(("Resilience:ConcurrencyLimiter:PermitLimit", "1"), ("Resilience:ConcurrencyLimiter:QueueLimit", "1")), handler);
		var client = CreateClient(provider);

		var first = GetAsync(client);
		var queued = GetAsync(client);
		release.SetResult(new HttpResponseMessage(HttpStatusCode.OK));

		await Task.WhenAll(first, queued);
		Assert.Equal(2, handler.Calls);
	}

	[Fact]
	public async Task Rejected_calls_are_reported()
	{
		var metrics = new FakeApiClientMetrics();
		var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
		var config = Config(("Resilience:MetricsPrefix", "Test"), ("Resilience:ConcurrencyLimiter:PermitLimit", "1"));
		using var provider = BuildProvider(config, new FakeHttpMessageHandler((_, _) => release.Task), metrics);
		var client = CreateClient(provider);

		var first = GetAsync(client);
		await Assert.ThrowsAsync<RateLimiterRejectedException>(() => GetAsync(client));
		release.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
		await first;

		Assert.Equal(["Test.Polly.BulkheadRejected"], metrics.Gauges);
	}

	[Fact]
	public async Task Fast_call_is_not_cut_by_the_timeout()
	{
		var handler = Delay(TimeSpan.FromMilliseconds(10));
		using var provider = BuildProvider(Config(("Resilience:Timeout:Timeout", "00:00:05")), handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}

	[Fact]
	public async Task Timeout_turned_off_lets_a_slow_call_finish()
	{
		var handler = Delay(TimeSpan.FromMilliseconds(300));
		using var provider = BuildProvider(Config(("Resilience:Timeout:Timeout", "00:00:00.010"), ("Resilience:Timeout:Enabled", "false")), handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}
}
