using System.Threading.Tasks;

namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Ignores every event. Registered when no <see cref="ApiClientBuilderExtensions.Metrics.IApiClientMetrics"/> is available.
/// </summary>
public sealed class NullPolicyEventHandler : IPolicyEventHandler
{
	/// <inheritdoc/>
	public ValueTask HandleEventAsync(PolicyEvent evt, PolicyEventArgs args, ClientPolicyOptions clientPolicyOptions) => default;
}
