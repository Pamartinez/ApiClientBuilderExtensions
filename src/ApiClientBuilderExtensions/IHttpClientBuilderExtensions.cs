using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ApiClientBuilderExtensions;
using ApiClientBuilderExtensions.Resilience;
using ApiClientBuilderExtensions.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Retry;
using Polly.Timeout;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
///     Extension methods for <see cref="IHttpClientBuilder"/> to configure API clients from <see cref="IConfiguration"/>.
/// </summary>
public static class IHttpClientBuilderExtensions
{
	internal const string ResilienceHandlerName = "ApiClient";
	internal const string LoggerCategory = "ApiClientBuilderExtensions";
	internal const string ResilienceSectionName = "Resilience";

	internal static readonly TimeSpan MaximumDelay = TimeSpan.FromDays(1);

	private static readonly ResiliencePropertyKey<Outcome<HttpResponseMessage>> FirstOutcomeKey = new("ApiClientBuilderExtensions.FirstOutcome");

	/// <summary>
	///     Configures a web service client with settings based on <see cref="IConfiguration"/>.
	/// </summary>
	/// <param name="httpClientBuilder">The builder for the web service client.</param>
	/// <param name="configuration">
	///     The configuration for the client. The <c>Client</c> section is bound to <see cref="ClientOptions"/>
	///     and the <c>Resilience</c> section to <see cref="ResilienceOptions"/>, merged over the shared defaults from
	///     <see cref="IServiceCollectionExtensions.AddApiClientDefaults"/>; a missing section is skipped.
	/// </param>
	/// <param name="rateLimitedResponsePredicate">
	///     Decides whether a response is rate limited, which triggers retries and the circuit breaker. Defaults to HTTP 429.
	///     Network errors (<see cref="HttpRequestException"/>) always count towards the circuit breaker.
	/// </param>
	/// <param name="circuitBreakerEnabled">
	///     Evaluated per request to decide whether the circuit breaker is active. When it returns false the breaker is bypassed,
	///     even if it is open. When null (default) the breaker is always active. If it throws, the breaker stays active. Useful with a launch toggle.
	///     Has no effect when the client has no circuit breaker.
	/// </param>
	/// <returns>The <see cref="IHttpClientBuilder"/> for method chaining.</returns>
	/// <remarks>
	///     The resilience pipeline runs, outermost first: retry, circuit breaker, concurrency limiter, per-try timeout.
	///     Invalid settings throw <see cref="InvalidOperationException"/> here, at registration.
	/// </remarks>
	/// <exception cref="InvalidOperationException">A setting is invalid, or <c>AddApiClient</c> was already called for this client.</exception>
	public static IHttpClientBuilder AddApiClient(
		this IHttpClientBuilder httpClientBuilder,
		IConfiguration configuration,
		Func<HttpResponseMessage, bool>? rateLimitedResponsePredicate = null,
		Func<IServiceProvider, bool>? circuitBreakerEnabled = null)
	{
		ArgumentNullException.ThrowIfNull(httpClientBuilder);
		ArgumentNullException.ThrowIfNull(configuration);

		var clientSection = configuration.GetSection("Client");
		var clientOptions = clientSection.Get<ClientOptions>();
		if (clientOptions != null) ValidateClientOptions(clientOptions, clientSection.Path);

		var oldSection = configuration.GetSection("ClientPolicy");
		if (oldSection.Exists())
			throw new InvalidOperationException($"{oldSection.Path} is no longer read: version 2 renamed it to Resilience, with one object per strategy. See \"Breaking changes from 1.x\" in the README.");

		var resilienceSection = configuration.GetSection(ResilienceSectionName);
		var resilienceOptions = ReadResilienceOptions(httpClientBuilder.Services, resilienceSection);

		RegisterClientName(httpClientBuilder);

		// A factory, so IApiClientMetrics registered after AddApiClient is still found.
		httpClientBuilder.Services.TryAddSingleton<IPolicyEventHandler>(sp => sp.GetService<IApiClientMetrics>() != null
			? ActivatorUtilities.CreateInstance<DefaultPolicyEventHandler>(sp)
			: new NullPolicyEventHandler());

		if (clientOptions != null) UseClientOptions(httpClientBuilder, clientOptions);

		if (resilienceOptions != null)
		{
			resilienceOptions.RateLimitedResponsePredicate = rateLimitedResponsePredicate;
			UseResilienceOptions(httpClientBuilder, resilienceOptions, circuitBreakerEnabled);
		}

		return httpClientBuilder;
	}

	/// <summary>
	///     Adds a <see cref="ResponseLoggingHandler{T}"/> that logs each request's path, status, duration and response body.
	/// </summary>
	/// <typeparam name="T">The logger category.</typeparam>
	/// <param name="httpClientBuilder">The builder for the web service client.</param>
	/// <param name="logLevel">The level to log at. Defaults to <see cref="LogLevel.Trace"/>.</param>
	/// <returns>The <see cref="IHttpClientBuilder"/> for method chaining.</returns>
	/// <remarks>
	///     Handlers run in the order they are added: after <see cref="AddApiClient"/> it logs every try, including retries;
	///     before it, one entry per call with the final response.
	/// </remarks>
	public static IHttpClientBuilder AddResponseLogging<T>(this IHttpClientBuilder httpClientBuilder, LogLevel logLevel = LogLevel.Trace)
	{
		ArgumentNullException.ThrowIfNull(httpClientBuilder);

		return httpClientBuilder.AddHttpMessageHandler(sp => new ResponseLoggingHandler<T>(sp.GetRequiredService<ILogger<T>>(), logLevel));
	}

	internal static IHttpClientBuilder UseClientOptions(IHttpClientBuilder httpClientBuilder, ClientOptions clientOptions) =>
		httpClientBuilder.ConfigureHttpClient(hc =>
		{
			if (!string.IsNullOrEmpty(clientOptions.BaseUrl)) hc.BaseAddress = new Uri(clientOptions.BaseUrl);
			if (clientOptions.Timeout != default) hc.Timeout = clientOptions.Timeout;
		});

	// The client's values are laid over the shared defaults key by key, so a client only lists what it changes.
	internal static ResilienceOptions? ReadResilienceOptions(IServiceCollection services, IConfigurationSection section)
	{
		var merged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
		var defaults = ApiClientDefaults.Find(services);
		if (defaults != null)
			foreach (var (key, value) in defaults.Values)
				merged[key] = value;

		foreach (var (key, value) in section.AsEnumerable(makePathsRelative: true))
			if (value != null || !merged.ContainsKey(key))
				merged[key] = value;

		if (merged.Count == 0) return null;

		var config = new ConfigurationBuilder().AddInMemoryCollection(merged).Build();
		var options = new ResilienceOptions();
		try
		{
			config.Bind(options);
		}
		catch (InvalidOperationException ex)
		{
			// The binder sees only the merged copy, so its paths lack the client's section.
			throw new InvalidOperationException(ex.Message.Replace(" at '", $" at '{section.Path}:"), ex);
		}

		// An empty object ("Retry": {}) binds to null, but still means "on, with Polly's defaults".
		options.Retry = Strategy(options.Retry, config, merged, nameof(ResilienceOptions.Retry), section.Path);
		options.CircuitBreaker = Strategy(options.CircuitBreaker, config, merged, nameof(ResilienceOptions.CircuitBreaker), section.Path);
		options.Timeout = Strategy(options.Timeout, config, merged, nameof(ResilienceOptions.Timeout), section.Path);
		options.ConcurrencyLimiter = Strategy(options.ConcurrencyLimiter, config, merged, nameof(ResilienceOptions.ConcurrencyLimiter), section.Path);

		ValidateResilienceOptions(options, section.Path);
		return options;
	}

	private static T? Strategy<T>(T? bound, IConfiguration config, Dictionary<string, string?> merged, string name, string path) where T : class, new()
	{
		if (!merged.ContainsKey(name)) return null;

		string enabled = config[$"{name}:Enabled"] ?? bool.TrueString;
		if (!bool.TryParse(enabled, out bool on))
			throw new InvalidOperationException($"{path}:{name}:Enabled must be true or false, but was '{enabled}'.");

		return on ? bound ?? new T() : null;
	}

	internal static IHttpClientBuilder UseResilienceOptions(
		IHttpClientBuilder httpClientBuilder,
		ResilienceOptions options,
		Func<IServiceProvider, bool>? circuitBreakerEnabled = null)
	{
		if (options.Retry == null && options.CircuitBreaker == null && options.Timeout == null && options.ConcurrencyLimiter == null) return httpClientBuilder;

		var isRateLimited = options.RateLimitedResponsePredicate ??= static m => m.StatusCode == HttpStatusCode.TooManyRequests;

		httpClientBuilder.AddResilienceHandler(ResilienceHandlerName, (pipeline, context) =>
		{
			var logger = context.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);
			var eventHandler = new SafePolicyEventHandler(context.ServiceProvider.GetRequiredService<IPolicyEventHandler>(), logger);

			if (options.Retry != null) pipeline.AddRetry(ConfigureRetry(options.Retry, options, isRateLimited, eventHandler));

			if (options.CircuitBreaker != null)
			{
				var breaker = new ResiliencePipelineBuilder<HttpResponseMessage>()
					.AddCircuitBreaker(ConfigureCircuitBreaker(options.CircuitBreaker, options, isRateLimited, eventHandler))
					.Build();

				if (circuitBreakerEnabled == null)
					pipeline.AddPipeline(breaker);
				else
					pipeline.AddStrategy(_ => new ToggleStrategy(breaker, () => IsCircuitBreakerEnabled(circuitBreakerEnabled, context.ServiceProvider, logger)), new ToggleStrategyOptions());
			}

			if (options.ConcurrencyLimiter != null)
				pipeline.AddRateLimiter(new RateLimiterStrategyOptions
				{
					DefaultRateLimiterOptions = options.ConcurrencyLimiter,
					OnRejected = args => eventHandler.HandleEventAsync(PolicyEvent.BulkheadRejected, new PolicyEventArgs(args.Context.OperationKey), options)
				});

			if (options.Timeout != null)
			{
				options.Timeout.OnTimeout = args => eventHandler.HandleEventAsync(PolicyEvent.Timeout, new PolicyEventArgs(args.Context.OperationKey), options);
				pipeline.AddTimeout(options.Timeout);
			}
		});

		return httpClientBuilder;
	}

	internal static void ValidateClientOptions(ClientOptions options, string path)
	{
		if (!string.IsNullOrEmpty(options.BaseUrl) && !Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _))
			throw new InvalidOperationException($"{path}:BaseUrl must be an absolute URL, but was '{options.BaseUrl}'.");

		var timeout = options.Timeout;
		if (timeout != default && timeout != System.Threading.Timeout.InfiniteTimeSpan &&
			(timeout < TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue))
			throw new InvalidOperationException($"{path}:Timeout must be positive and at most {TimeSpan.FromMilliseconds(int.MaxValue)}, but was {timeout}.");
	}

	// Polly checks these when the pipeline is first built, on the first request; checking here fails at startup instead.
	internal static void ValidateResilienceOptions(ResilienceOptions options, string path)
	{
		ValidateAttributes(options.Retry, $"{path}:{nameof(options.Retry)}");
		ValidateAttributes(options.CircuitBreaker, $"{path}:{nameof(options.CircuitBreaker)}");
		ValidateAttributes(options.Timeout, $"{path}:{nameof(options.Timeout)}");

		if (options.ConcurrencyLimiter is { } limiter)
		{
			if (limiter.PermitLimit <= 0)
				throw new InvalidOperationException($"{path}:ConcurrencyLimiter:PermitLimit must be above 0, but was {limiter.PermitLimit}.");
			if (limiter.QueueLimit < 0)
				throw new InvalidOperationException($"{path}:ConcurrencyLimiter:QueueLimit must be 0 or more, but was {limiter.QueueLimit}.");
		}
	}

	private static void ValidateAttributes(object? options, string path)
	{
		if (options == null) return;

		var results = new List<ValidationResult>();
		if (Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true)) return;

		throw new InvalidOperationException($"{path}: {string.Join(" ", results.Select(r => r.ErrorMessage))}");
	}

	// Two resilience handlers on one client multiply retries (MaxRetryAttempts 3 becomes 16 calls), so a second call is refused.
	private static void RegisterClientName(IHttpClientBuilder httpClientBuilder)
	{
		var registered = ApiClientNames.Find(httpClientBuilder.Services);

		if (registered == null)
		{
			registered = new ApiClientNames();
			httpClientBuilder.Services.AddSingleton(registered);
		}

		if (!registered.Add(httpClientBuilder.Name))
			throw new InvalidOperationException($"AddApiClient was already called for HTTP client '{httpClientBuilder.Name}'. Calling it again would stack a second resilience pipeline.");
	}

	private static bool IsCircuitBreakerEnabled(Func<IServiceProvider, bool> circuitBreakerEnabled, IServiceProvider serviceProvider, ILogger logger)
	{
		try
		{
			return circuitBreakerEnabled(serviceProvider);
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "The circuit breaker toggle threw; keeping the circuit breaker active.");
			return true;
		}
	}

	private static RetryStrategyOptions<HttpResponseMessage> ConfigureRetry(
		RetryStrategyOptions<HttpResponseMessage> retry,
		ResilienceOptions options,
		Func<HttpResponseMessage, bool> isRateLimited,
		IPolicyEventHandler eventHandler)
	{
		retry.DelayGenerator = args => new ValueTask<TimeSpan?>(GetRetryAfter(args.Outcome.Result));
		retry.ShouldHandle = args => new ValueTask<bool>(
			args.Outcome.Exception is BrokenCircuitException or TimeoutRejectedException ||
			(args.Outcome.Result != null && isRateLimited(args.Outcome.Result)));
		retry.OnRetry = args =>
		{
			var properties = args.Context.Properties;
			if (!properties.TryGetValue(FirstOutcomeKey, out var first))
			{
				first = args.Outcome;
				properties.Set(FirstOutcomeKey, first);
			}

			return eventHandler.HandleEventAsync(PolicyEvent.WaitRetry, new PolicyEventArgs(args.Context.OperationKey, args.AttemptNumber + 1, first), options);
		};

		return retry;
	}

	// null falls back to the configured backoff.
	internal static TimeSpan? GetRetryAfter(HttpResponseMessage? response)
	{
		var retryAfter = response?.Headers.RetryAfter;
		if ((retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow) is not TimeSpan delay) return null;

		return delay < TimeSpan.Zero ? TimeSpan.Zero : delay > MaximumDelay ? MaximumDelay : delay;
	}

	private static CircuitBreakerStrategyOptions<HttpResponseMessage> ConfigureCircuitBreaker(
		CircuitBreakerStrategyOptions<HttpResponseMessage> breaker,
		ResilienceOptions options,
		Func<HttpResponseMessage, bool> isRateLimited,
		IPolicyEventHandler eventHandler)
	{
		breaker.ShouldHandle = args => new ValueTask<bool>(
			args.Outcome.Exception is HttpRequestException ||
			(args.Outcome.Result != null && isRateLimited(args.Outcome.Result)));
		breaker.OnOpened = args => eventHandler.HandleEventAsync(PolicyEvent.CircuitBroken, new PolicyEventArgs(args.Context.OperationKey, Outcome: args.Outcome), options);
		breaker.OnClosed = args => eventHandler.HandleEventAsync(PolicyEvent.CircuitClosed, new PolicyEventArgs(args.Context.OperationKey, Outcome: args.Outcome), options);
		breaker.OnHalfOpened = args => eventHandler.HandleEventAsync(PolicyEvent.CircuitHalfOpen, new PolicyEventArgs(args.Context.OperationKey), options);

		return breaker;
	}
}
