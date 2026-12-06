namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Events raised while the resilience pipeline handles calls to the downstream service.
/// </summary>
public enum PolicyEvent
{
	BulkheadRejected,
	CircuitBroken,
	CircuitClosed,
	CircuitHalfOpen,
	WaitRetry,
	Timeout
}
