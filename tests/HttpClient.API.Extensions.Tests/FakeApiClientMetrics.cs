using System.Collections.Concurrent;
using HttpClient.API.Extensions.Metrics;

namespace HttpClient.API.Extensions.Tests;

internal sealed class FakeApiClientMetrics : IApiClientMetrics
{
	public ConcurrentQueue<string> Gauges { get; } = new();

	public void Gauge(string name, double value, params string[] tags) => Gauges.Enqueue(name);
	public void Counter(string name, long value, params string[] tags) { }
	public void Timer(string name, double milliseconds, params string[] tags) { }
}
