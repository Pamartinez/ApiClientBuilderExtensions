using System.Threading.Tasks;

namespace HttpClient.API.Extensions.Resilience;

/// <summary>
///     Ignores every event. Registered when no <see cref="HttpClient.API.Extensions.Metrics.IApiClientMetrics"/> is available.
/// </summary>
public sealed class NullPolicyEventHandler : IPolicyEventHandler
{
	/// <inheritdoc/>
	public ValueTask HandleEventAsync(PolicyEvent evt, PolicyEventArgs args, ResilienceOptions resilienceOptions) => default;
}
