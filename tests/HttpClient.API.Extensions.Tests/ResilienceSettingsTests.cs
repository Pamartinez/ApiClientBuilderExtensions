using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using HttpClient.API.Extensions.Resilience;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Polly;
using Polly.CircuitBreaker;
using Xunit;

namespace HttpClient.API.Extensions.Tests;

public class ResilienceSettingsTests : ApiClientTestBase
{
	private static IConfiguration Json(string json) =>
		new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

	private static ResilienceOptions? Read(IConfiguration client, IConfiguration? defaults = null)
	{
		var services = new ServiceCollection();
		if (defaults != null) services.AddApiClientDefaults(defaults);
		return IHttpClientBuilderExtensions.ReadResilienceOptions(services, client.GetSection("Resilience"));
	}

	private const string ReadmeExample = """
		{
		  "Resilience": {
		    "MetricsPrefix": "OrdersApi",
		    "Retry": { "MaxRetryAttempts": 4, "BackoffType": "Exponential", "UseJitter": true, "Delay": "00:00:01", "MaxDelay": "00:00:30" },
		    "CircuitBreaker": { "FailureRatio": 0.5, "MinimumThroughput": 10, "SamplingDuration": "00:00:20", "BreakDuration": "00:00:15" },
		    "Timeout": { "Timeout": "00:00:05" },
		    "ConcurrencyLimiter": { "PermitLimit": 20, "QueueLimit": 50 }
		  }
		}
		""";

	[Fact]
	public void Every_json_value_lands_on_the_polly_options()
	{
		var options = Read(Json(ReadmeExample))!;

		Assert.Equal("OrdersApi", options.MetricsPrefix);
		Assert.Equal(4, options.Retry!.MaxRetryAttempts);
		Assert.Equal(DelayBackoffType.Exponential, options.Retry.BackoffType);
		Assert.True(options.Retry.UseJitter);
		Assert.Equal(TimeSpan.FromSeconds(1), options.Retry.Delay);
		Assert.Equal(TimeSpan.FromSeconds(30), options.Retry.MaxDelay);
		Assert.Equal(0.5, options.CircuitBreaker!.FailureRatio);
		Assert.Equal(10, options.CircuitBreaker.MinimumThroughput);
		Assert.Equal(TimeSpan.FromSeconds(20), options.CircuitBreaker.SamplingDuration);
		Assert.Equal(TimeSpan.FromSeconds(15), options.CircuitBreaker.BreakDuration);
		Assert.Equal(TimeSpan.FromSeconds(5), options.Timeout!.Timeout);
		Assert.Equal(20, options.ConcurrencyLimiter!.PermitLimit);
		Assert.Equal(50, options.ConcurrencyLimiter.QueueLimit);
	}

	[Fact]
	public void Missing_objects_leave_their_strategy_off()
	{
		var options = Read(Config(("Resilience:Retry:MaxRetryAttempts", "2")))!;

		Assert.NotNull(options.Retry);
		Assert.Null(options.CircuitBreaker);
		Assert.Null(options.Timeout);
		Assert.Null(options.ConcurrencyLimiter);
	}

	[Fact]
	public void No_resilience_section_means_no_options()
	{
		Assert.Null(Read(Config(("Client:BaseUrl", "http://localhost/"))));
	}

	[Fact]
	public void Empty_object_turns_the_strategy_on_with_polly_defaults()
	{
		var options = Read(Json("""{ "Resilience": { "Retry": {}, "Timeout": {} } }"""))!;

		Assert.Equal(new Polly.Retry.RetryStrategyOptions<HttpResponseMessage>().MaxRetryAttempts, options.Retry!.MaxRetryAttempts);
		Assert.Equal(TimeSpan.FromSeconds(30), options.Timeout!.Timeout);
	}

	[Fact]
	public void Enabled_false_turns_a_strategy_off()
	{
		var options = Read(Config(("Resilience:Retry:Enabled", "false"), ("Resilience:Retry:MaxRetryAttempts", "2"), ("Resilience:Timeout:Timeout", "00:00:05")))!;

		Assert.Null(options.Retry);
		Assert.NotNull(options.Timeout);
	}

	[Fact]
	public async Task Polly_default_retry_count_applies_when_left_out()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		using var provider = BuildProvider(Config(("Resilience:Retry:Delay", "00:00:00.010")), handler);

		await GetAsync(CreateClient(provider));

		Assert.Equal(4, handler.Calls);
	}

	[Fact]
	public void Bad_value_names_the_client_path()
	{
		var config = Config(("OrdersApi:Resilience:Retry:MaxRetryAttempts", "0"));

		var ex = Assert.Throws<InvalidOperationException>(() => BuildProvider(config.GetSection("OrdersApi"), Respond(HttpStatusCode.OK)));

		Assert.StartsWith("OrdersApi:Resilience:Retry:", ex.Message);
	}

	[Fact]
	public void Old_client_policy_section_fails_with_a_migration_hint()
	{
		var ex = Assert.Throws<InvalidOperationException>(() => BuildProvider(Config(("ClientPolicy:MaxRetries", "3")), Respond(HttpStatusCode.OK)));

		Assert.Contains("renamed it to Resilience", ex.Message);
	}

	// ---------- Shared defaults ----------

	private static readonly IConfiguration SharedDefaults = Config(
		("MetricsPrefix", "Apis"),
		("Retry:MaxRetryAttempts", "3"), ("Retry:Delay", "00:00:01"), ("Retry:BackoffType", "Exponential"),
		("CircuitBreaker:FailureRatio", "0.5"));

	[Fact]
	public void Client_without_resilience_section_inherits_the_defaults()
	{
		var options = Read(Config(("Client:BaseUrl", "http://localhost/")), SharedDefaults)!;

		Assert.Equal("Apis", options.MetricsPrefix);
		Assert.Equal(3, options.Retry!.MaxRetryAttempts);
		Assert.Equal(0.5, options.CircuitBreaker!.FailureRatio);
	}

	[Fact]
	public void Client_overrides_one_value_and_keeps_the_others()
	{
		var options = Read(Config(("Resilience:Retry:MaxRetryAttempts", "5"), ("Resilience:MetricsPrefix", "Orders")), SharedDefaults)!;

		Assert.Equal("Orders", options.MetricsPrefix);
		Assert.Equal(5, options.Retry!.MaxRetryAttempts);
		Assert.Equal(TimeSpan.FromSeconds(1), options.Retry.Delay);
		Assert.Equal(DelayBackoffType.Exponential, options.Retry.BackoffType);
	}

	[Fact]
	public void Client_turns_off_a_shared_strategy()
	{
		var options = Read(Config(("Resilience:CircuitBreaker:Enabled", "false")), SharedDefaults)!;

		Assert.Null(options.CircuitBreaker);
		Assert.NotNull(options.Retry);
	}

	[Fact]
	public void Client_adds_a_strategy_the_defaults_do_not_have()
	{
		var options = Read(Config(("Resilience:ConcurrencyLimiter:PermitLimit", "20")), SharedDefaults)!;

		Assert.Equal(20, options.ConcurrencyLimiter!.PermitLimit);
		Assert.NotNull(options.Retry);
	}

	[Fact]
	public void Bad_shared_value_fails_with_the_client_path()
	{
		var services = new ServiceCollection();
		services.AddApiClientDefaults(Config(("Retry:MaxRetryAttempts", "0")));

		var ex = Assert.Throws<InvalidOperationException>(() => services.AddHttpClient("orders").AddApiClient(Config().GetSection("OrdersApi")));

		Assert.StartsWith("OrdersApi:Resilience:Retry:", ex.Message);
	}

	[Fact]
	public void Defaults_after_AddApiClient_are_refused()
	{
		var services = new ServiceCollection();
		services.AddHttpClient("orders").AddApiClient(Config());

		Assert.Throws<InvalidOperationException>(() => services.AddApiClientDefaults(SharedDefaults));
	}

	[Fact]
	public void Defaults_twice_are_refused()
	{
		var services = new ServiceCollection();
		services.AddApiClientDefaults(SharedDefaults);

		Assert.Throws<InvalidOperationException>(() => services.AddApiClientDefaults(SharedDefaults));
	}

	[Fact]
	public async Task Shared_circuit_breaker_runs_on_every_client()
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddApiClientDefaults(Config(("CircuitBreaker:FailureRatio", "1"), ("CircuitBreaker:MinimumThroughput", "2"), ("CircuitBreaker:BreakDuration", "00:00:05")));
		services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => Respond(HttpStatusCode.TooManyRequests)).AddApiClient(Config());
		using var provider = services.BuildServiceProvider();

		await GetAsync(CreateClient(provider));
		await GetAsync(CreateClient(provider));

		await Assert.ThrowsAsync<BrokenCircuitException>(() => GetAsync(CreateClient(provider)));
	}

	// ---------- Each strategy on its own ----------

	[Theory]
	[InlineData("Retry", "MaxRetryAttempts", "2")]
	[InlineData("CircuitBreaker", "FailureRatio", "0.5")]
	[InlineData("Timeout", "Timeout", "00:00:05")]
	[InlineData("ConcurrencyLimiter", "PermitLimit", "5")]
	public void One_object_turns_on_only_its_strategy(string strategy, string key, string value)
	{
		var options = Read(Config(($"Resilience:{strategy}:{key}", value)))!;

		Assert.Equal(strategy == "Retry", options.Retry != null);
		Assert.Equal(strategy == "CircuitBreaker", options.CircuitBreaker != null);
		Assert.Equal(strategy == "Timeout", options.Timeout != null);
		Assert.Equal(strategy == "ConcurrencyLimiter", options.ConcurrencyLimiter != null);
	}

	[Theory]
	[InlineData("Retry")]
	[InlineData("CircuitBreaker")]
	[InlineData("Timeout")]
	public void Empty_object_uses_polly_defaults(string strategy)
	{
		var options = Read(Json($$"""{ "Resilience": { "{{strategy}}": {} } }"""))!;

		switch (strategy)
		{
			case "Retry": Assert.Equal(3, options.Retry!.MaxRetryAttempts); break;
			case "CircuitBreaker": Assert.Equal(0.1, options.CircuitBreaker!.FailureRatio); Assert.Equal(100, options.CircuitBreaker.MinimumThroughput); break;
			case "Timeout": Assert.Equal(TimeSpan.FromSeconds(30), options.Timeout!.Timeout); break;
		}
	}

	[Fact]
	public void Empty_concurrency_limiter_fails_because_it_needs_a_permit_limit()
	{
		var ex = Assert.Throws<InvalidOperationException>(() => Read(Json("""{ "Resilience": { "ConcurrencyLimiter": {} } }""")));

		Assert.Equal("Resilience:ConcurrencyLimiter:PermitLimit must be above 0, but was 0.", ex.Message);
	}

	[Fact]
	public void Negative_queue_limit_fails_with_its_own_message()
	{
		var ex = Assert.Throws<InvalidOperationException>(() => Read(Config(("Resilience:ConcurrencyLimiter:PermitLimit", "1"), ("Resilience:ConcurrencyLimiter:QueueLimit", "-1"))));

		Assert.Equal("Resilience:ConcurrencyLimiter:QueueLimit must be 0 or more, but was -1.", ex.Message);
	}

	[Fact]
	public void Empty_resilience_object_means_no_options()
	{
		Assert.Null(Read(Json("""{ "Resilience": {} }""")));
	}

	[Fact]
	public void Only_metrics_prefix_turns_no_strategy_on()
	{
		var options = Read(Config(("Resilience:MetricsPrefix", "Orders")))!;

		Assert.Equal("Orders", options.MetricsPrefix);
		Assert.Null(options.Retry);
		Assert.Null(options.CircuitBreaker);
		Assert.Null(options.Timeout);
		Assert.Null(options.ConcurrencyLimiter);
	}

	[Fact]
	public void Keys_are_case_insensitive()
	{
		var options = Read(Config(("Resilience:retry:maxretryattempts", "6"), ("Resilience:CIRCUITBREAKER:ENABLED", "FALSE")))!;

		Assert.Equal(6, options.Retry!.MaxRetryAttempts);
		Assert.Null(options.CircuitBreaker);
	}

	// ---------- Enabled ----------

	[Theory]
	[InlineData("Retry")]
	[InlineData("CircuitBreaker")]
	[InlineData("Timeout")]
	[InlineData("ConcurrencyLimiter")]
	public void Enabled_false_turns_off_each_strategy(string strategy)
	{
		var options = Read(Config(($"Resilience:{strategy}:Enabled", "false"), ("Resilience:MetricsPrefix", "P")))!;

		Assert.Null(options.Retry);
		Assert.Null(options.CircuitBreaker);
		Assert.Null(options.Timeout);
		Assert.Null(options.ConcurrencyLimiter);
	}

	[Theory]
	[InlineData("true")]
	[InlineData("True")]
	[InlineData("TRUE")]
	public void Enabled_true_alone_turns_the_strategy_on_with_polly_defaults(string value)
	{
		var options = Read(Config(("Resilience:Retry:Enabled", value)))!;

		Assert.Equal(3, options.Retry!.MaxRetryAttempts);
	}

	[Theory]
	[InlineData("yes")]
	[InlineData("1")]
	[InlineData("")]
	public void Enabled_that_is_not_a_boolean_fails_with_the_path(string value)
	{
		var ex = Assert.Throws<InvalidOperationException>(() => Read(Config(("OrdersApi:Resilience:Timeout:Enabled", value)).GetSection("OrdersApi")));

		Assert.Equal($"OrdersApi:Resilience:Timeout:Enabled must be true or false, but was '{value}'.", ex.Message);
	}

	[Fact]
	public void Disabled_strategy_is_not_validated()
	{
		var options = Read(Config(("Resilience:Retry:Enabled", "false"), ("Resilience:Retry:MaxRetryAttempts", "0")))!;

		Assert.Null(options.Retry);
	}

	// ---------- Shared defaults: merge rules ----------

	private static ResilienceOptions? ReadWithJsonDefaults(string defaults, string client) =>
		Read(Json(client), Json(defaults).GetSection("Resilience"));

	[Fact]
	public void Shared_strategy_turned_off_stays_off_when_the_client_is_silent()
	{
		var options = Read(Config(("Client:BaseUrl", "http://localhost/")), Config(("Retry:Enabled", "false"), ("Retry:MaxRetryAttempts", "3"), ("MetricsPrefix", "Apis")))!;

		Assert.Null(options.Retry);
	}

	[Fact]
	public void Client_turns_back_on_a_shared_strategy_that_is_off_and_keeps_its_values()
	{
		var options = Read(Config(("Resilience:Retry:Enabled", "true")), Config(("Retry:Enabled", "false"), ("Retry:MaxRetryAttempts", "7")))!;

		Assert.Equal(7, options.Retry!.MaxRetryAttempts);
	}

	[Fact]
	public void Client_empty_object_keeps_the_shared_values()
	{
		var options = ReadWithJsonDefaults(
			"""{ "Resilience": { "Retry": { "MaxRetryAttempts": 7 } } }""",
			"""{ "Resilience": { "Retry": {} } }""")!;

		Assert.Equal(7, options.Retry!.MaxRetryAttempts);
	}

	[Fact]
	public void Client_json_null_keeps_the_shared_value_on_net10_and_fails_before()
	{
		ResilienceOptions? Act() => ReadWithJsonDefaults(
			"""{ "Resilience": { "Retry": { "MaxRetryAttempts": 7 } } }""",
			"""{ "Resilience": { "Retry": { "MaxRetryAttempts": null, "UseJitter": true } } }""");

#if NET10_0_OR_GREATER
		var options = Act()!;
		Assert.Equal(7, options.Retry!.MaxRetryAttempts);
		Assert.True(options.Retry.UseJitter);
#else
		// The .NET 8 and 9 JSON provider reads null as "", which no number binds from.
		var ex = Assert.Throws<InvalidOperationException>(Act);
		Assert.Contains("at 'Resilience:Retry:MaxRetryAttempts'", ex.Message);
#endif
	}

	[Fact]
	public void Shared_empty_object_turns_the_strategy_on_for_every_client()
	{
		var options = ReadWithJsonDefaults("""{ "Resilience": { "Timeout": {} } }""", """{ "Client": { "BaseUrl": "http://localhost/" } }""")!;

		Assert.Equal(TimeSpan.FromSeconds(30), options.Timeout!.Timeout);
	}

	[Fact]
	public void Empty_shared_section_changes_nothing()
	{
		Assert.Null(Read(Config(("Client:BaseUrl", "http://localhost/")), Config()));
	}

	[Fact]
	public void Defaults_can_be_a_configuration_root()
	{
		var root = Json("""{ "Retry": { "MaxRetryAttempts": 4 } }""");

		Assert.Equal(4, Read(Config(), root)!.Retry!.MaxRetryAttempts);
	}

	[Fact]
	public void Defaults_are_read_once_when_registered()
	{
		var shared = Config(("Retry:MaxRetryAttempts", "3"));
		var services = new ServiceCollection();
		services.AddApiClientDefaults(shared);

		shared["Retry:MaxRetryAttempts"] = "9";

		Assert.Equal(3, IHttpClientBuilderExtensions.ReadResilienceOptions(services, Config().GetSection("Resilience"))!.Retry!.MaxRetryAttempts);
	}

	[Fact]
	public void Each_client_gets_its_own_copy_of_the_shared_options()
	{
		var services = new ServiceCollection();
		services.AddApiClientDefaults(Config(("Retry:MaxRetryAttempts", "3")));

		var first = IHttpClientBuilderExtensions.ReadResilienceOptions(services, Config().GetSection("Resilience"))!;
		var second = IHttpClientBuilderExtensions.ReadResilienceOptions(services, Config().GetSection("Resilience"))!;

		Assert.NotSame(first.Retry, second.Retry);
	}

	[Fact]
	public void Shared_value_that_is_not_a_boolean_fails_with_the_client_path()
	{
		var services = new ServiceCollection();
		services.AddApiClientDefaults(Config(("CircuitBreaker:Enabled", "maybe")));

		var ex = Assert.Throws<InvalidOperationException>(() => services.AddHttpClient("orders").AddApiClient(Config(("OrdersApi:Client:BaseUrl", "http://localhost/")).GetSection("OrdersApi")));

		Assert.Equal("OrdersApi:Resilience:CircuitBreaker:Enabled must be true or false, but was 'maybe'.", ex.Message);
	}

	[Fact]
	public async Task Typed_client_also_gets_the_shared_settings()
	{
		var handler = Respond(HttpStatusCode.TooManyRequests);
		var services = new ServiceCollection();
		services.AddApiClientDefaults(Config(("Retry:MaxRetryAttempts", "2"), ("Retry:Delay", "00:00:00.010")));
		services.AddApiClient<ITyped, Typed>(Config()).ConfigurePrimaryHttpMessageHandler(() => handler);
		using var provider = services.BuildServiceProvider();

		await provider.GetRequiredService<ITyped>().Http.GetAsync("http://localhost/");

		Assert.Equal(3, handler.Calls);
	}

	public interface ITyped { System.Net.Http.HttpClient Http { get; } }
	public sealed class Typed(System.Net.Http.HttpClient http) : ITyped { public System.Net.Http.HttpClient Http { get; } = http; }

	[Theory]
	[InlineData("Retry:BackoffType", "Fibonacci")]
	[InlineData("Retry:MaxRetryAttempts", "many")]
	[InlineData("CircuitBreaker:BreakDuration", "soon")]
	[InlineData("ConcurrencyLimiter:PermitLimit", "1.5")]
	public void Unconvertible_value_names_the_client_path(string key, string value)
	{
		var ex = Assert.Throws<InvalidOperationException>(() => Read(Config(($"OrdersApi:Resilience:{key}", value)).GetSection("OrdersApi")));

		Assert.Contains($"at 'OrdersApi:Resilience:{key}'", ex.Message);
		Assert.NotNull(ex.InnerException);
	}

	[Fact]
	public void Unconvertible_shared_value_names_the_client_path()
	{
		var services = new ServiceCollection();
		services.AddApiClientDefaults(Config(("Retry:BackoffType", "Fibonacci")));

		var ex = Assert.Throws<InvalidOperationException>(() => services.AddHttpClient("orders").AddApiClient(Config().GetSection("OrdersApi")));

		Assert.Contains("at 'OrdersApi:Resilience:Retry:BackoffType'", ex.Message);
	}
}
