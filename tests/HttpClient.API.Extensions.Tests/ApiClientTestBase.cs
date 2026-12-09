using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HttpClient.API.Extensions.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HttpClient.API.Extensions.Tests;

public abstract class ApiClientTestBase
{
	protected const string ClientName = "test";

	internal static IConfiguration Config(params (string Key, string Value)[] settings)
	{
		var values = new Dictionary<string, string?>();
		foreach (var (key, value) in settings) values[key] = value;
		return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
	}

	internal static ServiceProvider BuildProvider(
		IConfiguration configuration,
		FakeHttpMessageHandler handler,
		FakeApiClientMetrics? metrics = null,
		Func<HttpResponseMessage, bool>? rateLimitedResponsePredicate = null,
		Func<IServiceProvider, bool>? circuitBreakerEnabled = null)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		if (metrics != null) services.AddSingleton<IApiClientMetrics>(metrics);

		services.AddHttpClient(ClientName)
			.ConfigurePrimaryHttpMessageHandler(() => handler)
			.AddApiClient(configuration, rateLimitedResponsePredicate, circuitBreakerEnabled);

		return services.BuildServiceProvider();
	}

	internal static System.Net.Http.HttpClient CreateClient(ServiceProvider provider) =>
		provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);

	internal static FakeHttpMessageHandler Respond(params HttpStatusCode[] statusCodes) =>
		new((call, _) => Task.FromResult(new HttpResponseMessage(statusCodes[Math.Min(call, statusCodes.Length) - 1])));

	internal static FakeHttpMessageHandler Delay(TimeSpan delay, int fastFromCall = int.MaxValue) =>
		new(async (call, token) =>
		{
			if (call < fastFromCall) await Task.Delay(delay, token);
			return new HttpResponseMessage(HttpStatusCode.OK);
		});

	internal static Task<HttpResponseMessage> GetAsync(System.Net.Http.HttpClient client) => client.GetAsync("http://localhost/resource", CancellationToken.None);
}
