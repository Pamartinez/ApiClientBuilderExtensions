using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace ApiClientBuilderExtensions.Resilience;

// A failing metrics or logging backend must not fail the HTTP call it is reporting on.
internal sealed class SafePolicyEventHandler : IPolicyEventHandler
{
	private readonly IPolicyEventHandler _inner;
	private readonly ILogger _logger;

	public SafePolicyEventHandler(IPolicyEventHandler inner, ILogger logger)
	{
		_inner = inner;
		_logger = logger;
	}

	public async ValueTask HandleEventAsync(PolicyEvent evt, PolicyEventArgs args, ClientPolicyOptions clientPolicyOptions)
	{
		try
		{
			await _inner.HandleEventAsync(evt, args, clientPolicyOptions).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Policy event handler {handler} threw while handling {event}.", _inner.GetType().Name, evt);
		}
	}
}
