using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class AddApiClientServiceCollectionTests : ApiClientTestBase
{
	public interface IOrdersClient
	{
		HttpClient Http { get; }
	}

	public sealed class OrdersClient(HttpClient http) : IOrdersClient
	{
		public HttpClient Http { get; } = http;
	}

	private static ServiceProvider Build(IConfiguration configuration, FakeHttpMessageHandler handler, Action<HttpClient>? configureClient = null)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddApiClient<IOrdersClient, OrdersClient>(configuration, configureClient)
			.ConfigurePrimaryHttpMessageHandler(() => handler);

		return services.BuildServiceProvider();
	}

	[Fact]
	public void Typed_client_gets_client_section()
	{
		using var provider = Build(Config(("Client:BaseUrl", "https://orders.example.com/")), Respond(HttpStatusCode.OK));

		var client = provider.GetRequiredService<IOrdersClient>();

		Assert.IsType<OrdersClient>(client);
		Assert.Equal(new Uri("https://orders.example.com/"), client.Http.BaseAddress);
	}

	[Fact]
	public void Configure_client_sets_default_headers()
	{
		var mediaType = new MediaTypeWithQualityHeaderValue("application/vnd.example.v1+json");
		using var provider = Build(Config(), Respond(HttpStatusCode.OK), http => http.DefaultRequestHeaders.Accept.Add(mediaType));

		var client = provider.GetRequiredService<IOrdersClient>();

		Assert.Contains(mediaType, client.Http.DefaultRequestHeaders.Accept);
	}

	[Fact]
	public void Configure_client_overrides_client_section()
	{
		using var provider = Build(Config(("Client:BaseUrl", "https://from-config.example.com/")), Respond(HttpStatusCode.OK),
			http => http.BaseAddress = new Uri("https://from-code.example.com/"));

		var client = provider.GetRequiredService<IOrdersClient>();

		Assert.Equal(new Uri("https://from-code.example.com/"), client.Http.BaseAddress);
	}

	[Fact]
	public async Task Client_policy_section_is_applied()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
		var config = Config(("ClientPolicy:MaxRetries", "2"), ("ClientPolicy:InitialRetryDelay", "00:00:00.010"), ("ClientPolicy:ExceptionsAllowedBeforeBreaking", "100"));
		using var provider = Build(config, handler);

		var response = await GetAsync(provider.GetRequiredService<IOrdersClient>().Http);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(2, handler.Calls);
	}
}
