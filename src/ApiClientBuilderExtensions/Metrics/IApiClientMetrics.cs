namespace ApiClientBuilderExtensions.Metrics;

/// <summary>
///     Reports custom metrics without tying the library to a metrics backend.
/// </summary>
/// <remarks>
///     Tags use the <c>key:value</c> form. A tag without a colon is reported as a key with no value.
///     Register an implementation with <c>services.AddApiClientMetrics()</c> for the built-in
///     <see cref="DiagnosticsApiClientMetrics"/>, or register your own to forward to another backend.
/// </remarks>
public interface IApiClientMetrics
{
	/// <summary>
	///     Counts how many times something happens, like requests or retries.
	/// </summary>
	void Counter(string name, long value, params string[] tags);

	/// <summary>
	///     Records the current value of something that goes up and down, like queue length.
	/// </summary>
	void Gauge(string name, double value, params string[] tags);

	/// <summary>
	///     Records a duration in milliseconds, so its distribution can be tracked.
	/// </summary>
	void Timer(string name, double milliseconds, params string[] tags);
}
