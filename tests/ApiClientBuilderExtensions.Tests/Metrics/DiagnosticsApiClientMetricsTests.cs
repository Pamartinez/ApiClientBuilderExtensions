using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ApiClientBuilderExtensions.Metrics;
using ApiClientBuilderExtensions.Resilience;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ApiClientBuilderExtensions.Tests.Metrics;

public class DiagnosticsApiClientMetricsTests : ApiClientTestBase
{
	private sealed record Measurement(string Instrument, string? Unit, double Value, Dictionary<string, object?> Tags);

	// Only listens to meters this test created, so parallel tests don't leak measurements in.
	private static (MeterListener Listener, ConcurrentQueue<Measurement> Measurements) Listen(Func<Meter, bool> include)
	{
		var measurements = new ConcurrentQueue<Measurement>();
		var listener = new MeterListener
		{
			InstrumentPublished = (instrument, l) =>
			{
				if (instrument.Meter.Name == DiagnosticsApiClientMetrics.MeterName && include(instrument.Meter)) l.EnableMeasurementEvents(instrument);
			}
		};

		void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
			measurements.Enqueue(new(instrument.Name, instrument.Unit, value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value)));

		listener.SetMeasurementEventCallback<long>((i, v, t, _) => Record(i, v, t));
		listener.SetMeasurementEventCallback<double>((i, v, t, _) => Record(i, v, t));
		listener.Start();
		return (listener, measurements);
	}

	private sealed class OwnedMeterFactory : IMeterFactory
	{
		public readonly List<Meter> Meters = [];

		public Meter Create(MeterOptions options)
		{
			var meter = new Meter(options);
			Meters.Add(meter);
			return meter;
		}

		public void Dispose() => Meters.ForEach(m => m.Dispose());
	}

	[Fact]
	public void Records_counter_gauge_and_timer_with_tags()
	{
		using var factory = new OwnedMeterFactory();
		var (listener, measurements) = Listen(m => factory.Meters.Contains(m));
		using var _ = listener;
		using var metrics = new DiagnosticsApiClientMetrics(factory);

		metrics.Counter("qa.calls", 3, "client:orders", "region:us");
		metrics.Gauge("qa.queue", 7.5);
		metrics.Timer("qa.duration", 12.5, "flag");

		Assert.Collection(measurements,
			m =>
			{
				Assert.Equal(("qa.calls", 3d), (m.Instrument, m.Value));
				Assert.Equal("orders", m.Tags["client"]);
				Assert.Equal("us", m.Tags["region"]);
			},
			m => Assert.Equal(("qa.queue", 7.5, 0), (m.Instrument, m.Value, m.Tags.Count)),
			m =>
			{
				Assert.Equal(("qa.duration", "ms", 12.5), (m.Instrument, m.Unit, m.Value));
				Assert.True(m.Tags.ContainsKey("flag"));
				Assert.Null(m.Tags["flag"]);
			});
	}

	[Fact]
	public void Same_name_reuses_one_instrument()
	{
		using var factory = new OwnedMeterFactory();
		var (listener, measurements) = Listen(m => factory.Meters.Contains(m));
		using var _ = listener;
		using var metrics = new DiagnosticsApiClientMetrics(factory);

		metrics.Counter("qa.calls", 1);
		metrics.Counter("qa.calls", 2);

		Assert.Equal([1d, 2d], measurements.Select(m => m.Value));
	}

	[Theory]
	[InlineData("key:value:more", "key", "value:more")]
	[InlineData(":value", "", "value")]
	[InlineData("key:", "key", "")]
	public void Tag_splits_on_first_colon(string tag, string key, string value)
	{
		var pair = Assert.Single(DiagnosticsApiClientMetrics.ToTagList([tag]));
		Assert.Equal((key, (object?) value), (pair.Key, pair.Value));
	}

	[Fact]
	public void Null_and_empty_tags_are_ignored()
	{
		Assert.Empty(DiagnosticsApiClientMetrics.ToTagList(null));
		Assert.Empty(DiagnosticsApiClientMetrics.ToTagList(["", null!]));
	}

	[Fact]
	public void Without_factory_the_meter_is_owned_and_disposed()
	{
		var metrics = new DiagnosticsApiClientMetrics();
		metrics.Counter("qa.calls", 1);

		metrics.Dispose();
		metrics.Counter("qa.calls", 1);
	}

	[Fact]
	public void AddApiClientMetrics_turns_on_the_default_event_handler()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddHttpClient(ClientName).AddApiClient(Config());
		services.AddApiClientMetrics();
		using var provider = services.BuildServiceProvider();

		Assert.IsType<DiagnosticsApiClientMetrics>(provider.GetRequiredService<IApiClientMetrics>());
		Assert.IsType<DefaultPolicyEventHandler>(provider.GetRequiredService<IPolicyEventHandler>());
	}

	[Fact]
	public void AddApiClientMetrics_keeps_an_existing_registration()
	{
		var services = new ServiceCollection();
		services.AddSingleton<IApiClientMetrics>(NullApiClientMetrics.Instance);
		services.AddApiClientMetrics();
		using var provider = services.BuildServiceProvider();

		Assert.Same(NullApiClientMetrics.Instance, provider.GetRequiredService<IApiClientMetrics>());
	}

	[Fact]
	public async Task Retries_are_reported_end_to_end()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddMetrics();
		services.AddApiClientMetrics();
		services.AddHttpClient(ClientName)
			.ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.TooManyRequests, HttpStatusCode.OK))
			.AddApiClient(Config(("ClientPolicy:MaxRetries", "2"), ("ClientPolicy:InitialRetryDelay", "00:00:00.010"),
				("ClientPolicy:ExceptionsAllowedBeforeBreaking", "100"), ("ClientPolicy:MetricsPrefix", "Orders")));
		using var provider = services.BuildServiceProvider();
		var factory = provider.GetRequiredService<IMeterFactory>();
		var (listener, measurements) = Listen(m => m.Scope == factory);
		using var _ = listener;

		await GetAsync(CreateClient(provider));

		var retry = Assert.Single(measurements);
		Assert.Equal(("Orders.Polly.WaitRetry.TooManyRequests.RT-1", 1d), (retry.Instrument, retry.Value));
	}
}
