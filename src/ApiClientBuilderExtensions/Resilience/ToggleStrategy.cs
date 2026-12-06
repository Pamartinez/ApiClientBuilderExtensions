using System;
using System.Net.Http;
using System.Threading.Tasks;
using Polly;

namespace ApiClientBuilderExtensions.Resilience;

// Runs the inner pipeline only while enabled, so a disabled circuit breaker is bypassed even when open.
internal sealed class ToggleStrategy : ResilienceStrategy<HttpResponseMessage>
{
	private readonly Func<bool> _enabled;
	private readonly ResiliencePipeline<HttpResponseMessage> _inner;

	public ToggleStrategy(ResiliencePipeline<HttpResponseMessage> inner, Func<bool> enabled)
	{
		_inner = inner;
		_enabled = enabled;
	}

	protected override ValueTask<Outcome<HttpResponseMessage>> ExecuteCore<TState>(
		Func<ResilienceContext, TState, ValueTask<Outcome<HttpResponseMessage>>> callback,
		ResilienceContext context,
		TState state) =>
		_enabled() ? _inner.ExecuteOutcomeAsync(callback, context, state) : callback(context, state);
}

internal sealed class ToggleStrategyOptions : ResilienceStrategyOptions;
