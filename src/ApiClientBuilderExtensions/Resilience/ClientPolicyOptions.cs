using System;
using System.Net.Http;

namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Resilience settings for the client, bound from the <c>ClientPolicy</c> configuration section.
/// </summary>
public class ClientPolicyOptions
{
	private int _exceptionsAllowedBeforeBreaking = 1;

	/// <summary>
	///     Maximum number of simultaneous calls through the client. 0 disables the concurrency limiter.
	/// </summary>
	public int MaxParallelization { get; set; }

	/// <summary>
	///     When <see cref="MaxParallelization"/> is reached, allow this number of additional calls to queue up.
	/// </summary>
	public int MaxQueuingActions { get; set; }

	/// <summary>
	///     The maximum number of retries after a timeout, an open circuit, or a rate-limited response.
	/// </summary>
	public int MaxRetries { get; set; }

	/// <summary>
	///     The first retry delay; each later retry doubles it. Also the circuit breaker's break duration.
	///     Leave unset to disable both retries and the circuit breaker.
	/// </summary>
	public TimeSpan InitialRetryDelay { get; set; }

	/// <summary>
	///     The per-try timeout, applied to the first attempt and to each retry.
	/// </summary>
	public TimeSpan Timeout { get; set; }

	/// <summary>
	///     The prefix to use when generating metrics. Leave <see langword="null"/> to disable metrics.
	/// </summary>
	public string? MetricsPrefix { get; set; }

	/// <summary>
	///     The number of failures before the circuit breaker opens. Values below 1 become 1.
	/// </summary>
	/// <remarks>
	///     The Polly v8 circuit breaker cannot open on fewer than 2 calls, so 1 behaves as 2.
	/// </remarks>
	public int ExceptionsAllowedBeforeBreaking
	{
		get => _exceptionsAllowedBeforeBreaking;
		set => _exceptionsAllowedBeforeBreaking = value < 1 ? 1 : value;
	}

	/// <summary>
	///     Decides whether a response is rate limited. Defaults to HTTP 429 (TooManyRequests).
	/// </summary>
	public Func<HttpResponseMessage, bool>? RateLimitedResponsePredicate { get; set; }

	/// <inheritdoc/>
	public override string ToString() =>
		$"MaxParallelization: {MaxParallelization}, MaxQueueingActions: {MaxQueuingActions}, MaxRetries: {MaxRetries}, InitialRetryDelay: {InitialRetryDelay}, Timeout: {Timeout}, MetricsPrefix: {MetricsPrefix}, RateLimitedResponsePredicate Defined: {RateLimitedResponsePredicate != null}";
}
