using System;
using System.Net.Http;
using System.Threading.RateLimiting;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Resilience settings for the client, bound from the <c>Resilience</c> configuration section and merged over
///     the shared defaults from <c>AddApiClientDefaults</c>. Each strategy runs only when its object is present
///     and not turned off with <c>"Enabled": false</c>; values left out keep Polly's defaults.
/// </summary>
/// <remarks>
///     Delegates such as <c>ShouldHandle</c> and the event callbacks are set by the library and can't be configured.
/// </remarks>
public class ResilienceOptions
{
	/// <summary>
	///     The prefix to use when generating metrics. Leave <see langword="null"/> to disable metrics.
	/// </summary>
	public string? MetricsPrefix { get; set; }

	/// <summary>
	///     Retries after a timeout, an open circuit, or a rate-limited response. A <c>Retry-After</c> header replaces the backoff delay.
	/// </summary>
	public RetryStrategyOptions<HttpResponseMessage>? Retry { get; set; }

	/// <summary>
	///     Opens after rate-limited responses or network errors (<see cref="HttpRequestException"/>).
	/// </summary>
	public CircuitBreakerStrategyOptions<HttpResponseMessage>? CircuitBreaker { get; set; }

	/// <summary>
	///     The per-try timeout, applied to the first attempt and to each retry.
	/// </summary>
	public TimeoutStrategyOptions? Timeout { get; set; }

	/// <summary>
	///     Limits simultaneous calls; calls past <c>PermitLimit</c> and <c>QueueLimit</c> are rejected.
	/// </summary>
	public ConcurrencyLimiterOptions? ConcurrencyLimiter { get; set; }

	/// <summary>
	///     Decides whether a response is rate limited. Defaults to HTTP 429 (TooManyRequests).
	/// </summary>
	public Func<HttpResponseMessage, bool>? RateLimitedResponsePredicate { get; set; }
}
