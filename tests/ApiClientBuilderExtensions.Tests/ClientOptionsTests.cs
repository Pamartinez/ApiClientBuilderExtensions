using System;
using System.Net;
using System.Threading.Tasks;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class ClientOptionsTests : ApiClientTestBase
{
	[Fact]
	public void Client_section_sets_base_address_and_timeout()
	{
		using var provider = BuildProvider(Config(("Client:BaseUrl", "https://api.example.com/"), ("Client:Timeout", "00:00:07")), Respond(HttpStatusCode.OK));

		var client = CreateClient(provider);

		Assert.Equal(new Uri("https://api.example.com/"), client.BaseAddress);
		Assert.Equal(TimeSpan.FromSeconds(7), client.Timeout);
	}

	[Fact]
	public void Missing_client_section_keeps_defaults()
	{
		using var provider = BuildProvider(Config(), Respond(HttpStatusCode.OK));

		var client = CreateClient(provider);

		Assert.Null(client.BaseAddress);
		Assert.Equal(TimeSpan.FromSeconds(100), client.Timeout);
	}

	[Fact]
	public async Task Missing_policy_section_adds_no_resilience()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(), handler);

		var response = await GetAsync(CreateClient(provider));

		Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
		Assert.Equal(1, handler.Calls);
	}

	[Fact]
	public void Infinite_client_timeout_is_allowed()
	{
		using var provider = BuildProvider(Config(("Client:Timeout", "-00:00:00.001")), Respond(HttpStatusCode.OK));

		Assert.Equal(System.Threading.Timeout.InfiniteTimeSpan, CreateClient(provider).Timeout);
	}

	[Fact]
	public void Client_timeout_over_the_maximum_fails_at_registration()
	{
		var ex = Assert.Throws<InvalidOperationException>(() => BuildProvider(Config(("Client:Timeout", "30.00:00:00")), Respond(HttpStatusCode.OK)));

		Assert.StartsWith("Client:Timeout must be positive", ex.Message);
	}

	[Fact]
	public void Empty_base_url_is_ignored()
	{
		using var provider = BuildProvider(Config(("Client:BaseUrl", ""), ("Client:Timeout", "00:00:03")), Respond(HttpStatusCode.OK));

		Assert.Null(CreateClient(provider).BaseAddress);
	}
}
