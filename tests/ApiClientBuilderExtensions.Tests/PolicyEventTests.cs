using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ApiClientBuilderExtensions.Resilience;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.CircuitBreaker;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class PolicyEventTests : ApiClientTestBase
{
	[Fact]
	public void Default_handler_is_registered_when_metrics_are_available()
	{
		using var provider = BuildProvider(Config(), Respond(HttpStatusCode.OK), new FakeApiClientMetrics());

		Assert.IsType<DefaultPolicyEventHandler>(provider.GetRequiredService<IPolicyEventHandler>());
	}

	[Fact]
	public void Null_handler_is_registered_without_metrics()
	{
		using var provider = BuildProvider(Config(), Respond(HttpStatusCode.OK));

		Assert.IsType<NullPolicyEventHandler>(provider.GetRequiredService<IPolicyEventHandler>());
	}

	[Fact]
	public async Task Retries_report_the_first_failure_with_retry_number()
	{
		var metrics = new FakeApiClientMetrics();
		var config = Config(("ClientPolicy:MaxRetries", "2"), ("ClientPolicy:InitialRetryDelay", "00:00:00.010"),
			("ClientPolicy:ExceptionsAllowedBeforeBreaking", "100"), ("ClientPolicy:MetricsPrefix", "Test"));
		using var provider = BuildProvider(config, Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable), metrics,
			r => r.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable);

		await GetAsync(CreateClient(provider));

		Assert.Equal(["Test.Polly.WaitRetry.TooManyRequests.RT-1", "Test.Polly.WaitRetry.TooManyRequests.RT-2"], metrics.Gauges);
	}

	[Fact]
	public async Task Opening_the_circuit_is_reported()
	{
		var metrics = new FakeApiClientMetrics();
		var config = Config(("ClientPolicy:InitialRetryDelay", "00:00:05"), ("ClientPolicy:ExceptionsAllowedBeforeBreaking", "2"), ("ClientPolicy:MetricsPrefix", "Test"));
		using var provider = BuildProvider(config, Respond(HttpStatusCode.TooManyRequests), metrics);
		var client = CreateClient(provider);

		await GetAsync(client);
		await GetAsync(client);
		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(client));

		Assert.Equal(["Test.Polly.CircuitBroken"], metrics.Gauges);
	}

	[Fact]
	public async Task Timeouts_are_reported()
	{
		var metrics = new FakeApiClientMetrics();
		var config = Config(("ClientPolicy:Timeout", "00:00:00.050"), ("ClientPolicy:MetricsPrefix", "Test"));
		using var provider = BuildProvider(config, Delay(System.TimeSpan.FromSeconds(5)), metrics);

		await Assert.ThrowsAnyAsync<System.Exception>(() => GetAsync(CreateClient(provider)));

		Assert.Equal(["Test.Polly.Timeout"], metrics.Gauges);
	}

	[Fact]
	public async Task Blank_metrics_prefix_reports_nothing()
	{
		var metrics = new FakeApiClientMetrics();
		var handler = new DefaultPolicyEventHandler(NullLogger<DefaultPolicyEventHandler>.Instance, metrics);

		await handler.HandleEventAsync(PolicyEvent.CircuitBroken, new PolicyEventArgs("op", Outcome: Outcome.FromResult(new HttpResponseMessage())), new ClientPolicyOptions { MetricsPrefix = " " });

		Assert.Empty(metrics.Gauges);
	}

	[Fact]
	public async Task Exception_retries_are_named_by_exception_type()
	{
		var metrics = new FakeApiClientMetrics();
		var handler = new DefaultPolicyEventHandler(NullLogger<DefaultPolicyEventHandler>.Instance, metrics);

		await handler.HandleEventAsync(PolicyEvent.WaitRetry, new PolicyEventArgs(null, 1, Outcome.FromException<HttpResponseMessage>(new BrokenCircuitException())), new ClientPolicyOptions { MetricsPrefix = "Test" });

		Assert.Equal(["Test.Polly.WaitRetry.Polly.CircuitBreaker.BrokenCircuitException.RT-1"], metrics.Gauges);
	}
}
