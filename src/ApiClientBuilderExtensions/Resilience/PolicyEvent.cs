namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Events raised while the resilience pipeline handles calls to the downstream service.
/// </summary>
public enum PolicyEvent
{
	/// <summary>A call was rejected because the concurrency limit and its queue were both full.</summary>
	BulkheadRejected,

	/// <summary>The circuit breaker opened; calls fail fast until the break duration ends.</summary>
	CircuitBroken,

	/// <summary>The circuit breaker closed again and calls flow normally.</summary>
	CircuitClosed,

	/// <summary>The break duration ended; the next call tests whether the service has recovered.</summary>
	CircuitHalfOpen,

	/// <summary>A call failed and is about to be retried after a delay.</summary>
	WaitRetry,

	/// <summary>A single try took longer than the per-try timeout.</summary>
	Timeout
}
