using ApiClientBuilderExtensions.Resilience;
using Xunit;

namespace ApiClientBuilderExtensions.Tests;

public class ClientPolicyOptionsTests
{
	[Theory]
	[InlineData(0, 1)]
	[InlineData(-5, 1)]
	[InlineData(3, 3)]
	public void Exceptions_allowed_before_breaking_is_at_least_one(int value, int expected) =>
		Assert.Equal(expected, new ClientPolicyOptions { ExceptionsAllowedBeforeBreaking = value }.ExceptionsAllowedBeforeBreaking);
}
