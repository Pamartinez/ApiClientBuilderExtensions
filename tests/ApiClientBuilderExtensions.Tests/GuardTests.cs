using System;
using ApiClientBuilderExtensions.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class GuardTests : ApiClientTestBase
{
	public interface IClient;
	public sealed class Client : IClient;

	[Fact]
	public void Null_arguments_are_refused()
	{
		var services = new ServiceCollection();
		var builder = services.AddHttpClient("x");

		Assert.Throws<ArgumentNullException>("httpClientBuilder", () => IHttpClientBuilderExtensions.AddApiClient(null!, Config()));
		Assert.Throws<ArgumentNullException>("configuration", () => builder.AddApiClient(null!));
		Assert.Throws<ArgumentNullException>("httpClientBuilder", () => IHttpClientBuilderExtensions.AddResponseLogging<GuardTests>(null!));
		Assert.Throws<ArgumentNullException>("services", () => IServiceCollectionExtensions.AddApiClient<IClient, Client>(null!, Config()));
		Assert.Throws<ArgumentNullException>("services", () => IServiceCollectionExtensions.AddApiClientDefaults(null!, Config()));
		Assert.Throws<ArgumentNullException>("resilienceSection", () => services.AddApiClientDefaults(null!));
		Assert.Throws<ArgumentNullException>("services", () => IServiceCollectionExtensions.AddApiClientMetrics(null!));
	}

	[Fact]
	public void Refused_registration_leaves_no_client_name_behind()
	{
		var services = new ServiceCollection();

		Assert.Throws<InvalidOperationException>(() => services.AddHttpClient("x").AddApiClient(Config(("Resilience:Retry:MaxRetryAttempts", "0"))));

		services.AddHttpClient("x").AddApiClient(Config());
	}

	[Fact]
	public void Defaults_are_allowed_after_a_refused_registration()
	{
		var services = new ServiceCollection();
		Assert.Throws<InvalidOperationException>(() => services.AddHttpClient("x").AddApiClient(Config(("Client:BaseUrl", "nope"))));

		services.AddApiClientDefaults(Config(("Retry:MaxRetryAttempts", "2")));
	}

	[Fact]
	public void Null_metrics_ignores_every_call()
	{
		IApiClientMetrics metrics = NullApiClientMetrics.Instance;

		metrics.Counter("c", 1, "k:v");
		metrics.Gauge("g", 1);
		metrics.Timer("t", 1);

		Assert.Same(NullApiClientMetrics.Instance, metrics);
	}
}
