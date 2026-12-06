namespace ApiClientBuilderExtensions.Metrics;

/// <summary>
///     Discards every metric. Useful in tests.
/// </summary>
public sealed class NullApiClientMetrics : IApiClientMetrics
{
	public static NullApiClientMetrics Instance { get; } = new();

	public void Counter(string name, long value, params string[] tags) { }

	public void Gauge(string name, double value, params string[] tags) { }

	public void Timer(string name, double milliseconds, params string[] tags) { }
}
