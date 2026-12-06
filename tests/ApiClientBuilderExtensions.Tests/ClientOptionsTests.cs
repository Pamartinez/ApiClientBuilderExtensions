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
}
