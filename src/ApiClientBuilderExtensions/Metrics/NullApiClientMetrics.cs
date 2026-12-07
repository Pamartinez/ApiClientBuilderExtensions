namespace ApiClientBuilderExtensions.Metrics;

/// <summary>
///     Discards every metric. Useful in tests.
/// </summary>
public sealed class NullApiClientMetrics : IApiClientMetrics
{
	/// <summary>The shared instance.</summary>
	public static NullApiClientMetrics Instance { get; } = new();

	/// <inheritdoc/>
	public void Counter(string name, long value, params string[] tags) { }

	/// <inheritdoc/>
	public void Gauge(string name, double value, params string[] tags) { }

	/// <inheritdoc/>
	public void Timer(string name, double milliseconds, params string[] tags) { }
}
