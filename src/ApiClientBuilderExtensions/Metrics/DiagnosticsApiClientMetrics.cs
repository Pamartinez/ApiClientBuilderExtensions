using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ApiClientBuilderExtensions.Metrics;

/// <summary>
///     Reports metrics through <see cref="System.Diagnostics.Metrics"/>, on a meter named <see cref="MeterName"/>.
///     Collect them with OpenTelemetry, <c>dotnet-counters</c>, or any other <see cref="MeterListener"/>.
/// </summary>
/// <remarks>
///     Each metric name becomes its own instrument: a counter, a gauge, or a histogram in milliseconds for timers.
/// </remarks>
public sealed class DiagnosticsApiClientMetrics : IApiClientMetrics, IDisposable
{
	/// <summary>
	///     The name of the meter all instruments are created on.
	/// </summary>
	public const string MeterName = "ApiClientBuilderExtensions";

	private readonly Meter _meter;
	private readonly bool _ownsMeter;
	private readonly ConcurrentDictionary<string, Counter<long>> _counters = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, Gauge<double>> _gauges = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, Histogram<double>> _timers = new(StringComparer.Ordinal);

	/// <param name="meterFactory">Creates the meter, so it is disposed with the service provider. When null, this instance owns the meter.</param>
	public DiagnosticsApiClientMetrics(IMeterFactory? meterFactory = null)
	{
		_ownsMeter = meterFactory == null;
		_meter = meterFactory?.Create(MeterName) ?? new Meter(MeterName);
	}

	/// <inheritdoc/>
	public void Counter(string name, long value, params string[] tags) =>
		_counters.GetOrAdd(name, n => _meter.CreateCounter<long>(n)).Add(value, ToTagList(tags));

	/// <inheritdoc/>
	public void Gauge(string name, double value, params string[] tags) =>
		_gauges.GetOrAdd(name, n => _meter.CreateGauge<double>(n)).Record(value, ToTagList(tags));

	/// <inheritdoc/>
	public void Timer(string name, double milliseconds, params string[] tags) =>
		_timers.GetOrAdd(name, n => _meter.CreateHistogram<double>(n, "ms")).Record(milliseconds, ToTagList(tags));

	/// <summary>Disposes the meter if this instance created it; a meter from <see cref="IMeterFactory"/> is left to the factory.</summary>
	public void Dispose()
	{
		if (_ownsMeter) _meter.Dispose();
	}

	internal static TagList ToTagList(string[]? tags)
	{
		var list = new TagList();
		if (tags == null) return list;

		foreach (string tag in tags)
		{
			if (string.IsNullOrEmpty(tag)) continue;

			int colon = tag.IndexOf(':');
			list.Add(colon < 0
				? new(tag, null)
				: new(tag.Substring(0, colon), tag.Substring(colon + 1)));
		}

		return list;
	}
}
