using System.Threading.Tasks;

namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Receives resilience events, for logging and metrics.
/// </summary>
public interface IPolicyEventHandler
{
	/// <summary>
	///     Handles one resilience event. Runs on the request path, so keep it fast.
	/// </summary>
	/// <param name="evt">The event that happened.</param>
	/// <param name="args">Details of the call: operation key, retry number and outcome.</param>
	/// <param name="clientPolicyOptions">The policy settings of the client that raised the event.</param>
	/// <returns>A task that completes when the event is handled.</returns>
	ValueTask HandleEventAsync(PolicyEvent evt, PolicyEventArgs args, ClientPolicyOptions clientPolicyOptions);
}
