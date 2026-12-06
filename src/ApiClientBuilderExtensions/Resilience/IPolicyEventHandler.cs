using System.Threading.Tasks;

namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Receives resilience events, for logging and metrics.
/// </summary>
public interface IPolicyEventHandler
{
	ValueTask HandleEventAsync(PolicyEvent evt, PolicyEventArgs args, ClientPolicyOptions clientPolicyOptions);
}
