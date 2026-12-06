using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using ApiClientBuilderExtensions;
using ApiClientBuilderExtensions.Resilience;
using ApiClientBuilderExtensions.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

	// Polly v8 limits.
	internal static readonly TimeSpan MinimumBreakDuration = TimeSpan.FromMilliseconds(500);
	internal static readonly TimeSpan MinimumTimeout = TimeSpan.FromMilliseconds(10);
	internal static readonly TimeSpan MaximumDelay = TimeSpan.FromDays(1);

	private static readonly ResiliencePropertyKey<Outcome<HttpResponseMessage>> FirstOutcomeKey = new("ApiClientBuilderExtensions.FirstOutcome");

	/// <summary>
	///     Configures a web service client with settings based on <see cref="IConfiguration"/>.
	/// </summary>
	/// <param name="httpClientBuilder">The builder for the web service client.</param>
	/// <param name="configuration">
	///     The configuration for the client. The <c>Client</c> section is bound to <see cref="ClientOptions"/>
	///     and the <c>ClientPolicy</c> section to <see cref="ClientPolicyOptions"/>; a missing section is skipped.
	/// </param>
	/// <param name="rateLimitedResponsePredicate">
	///     Decides whether a response is rate limited, which triggers retries and the circuit breaker. Defaults to HTTP 429.
	///     Network errors (<see cref="HttpRequestException"/>) always count towards the circuit breaker.
	/// </param>
	/// <param name="circuitBreakerEnabled">
	///     Evaluated per request to decide whether the circuit breaker is active. When it returns false the breaker is bypassed,
	///     even if it is open. When null (default) the breaker is always active. If it throws, the breaker stays active. Useful with a launch toggle.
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

		var policySection = configuration.GetSection("ClientPolicy");
		var clientPolicyOptions = policySection.Get<ClientPolicyOptions>();
		if (clientPolicyOptions != null) ValidateClientPolicyOptions(clientPolicyOptions, policySection.Path);

		RegisterClientName(httpClientBuilder);

		// A factory, so IApiClientMetrics registered after AddApiClient is still found.
		httpClientBuilder.Services.TryAddSingleton<IPolicyEventHandler>(sp => sp.GetService<IApiClientMetrics>() != null
			? ActivatorUtilities.CreateInstance<DefaultPolicyEventHandler>(sp)
			: new NullPolicyEventHandler());

		if (clientOptions != null) UseClientOptions(httpClientBuilder, clientOptions);

		if (clientPolicyOptions != null)
		{
			clientPolicyOptions.RateLimitedResponsePredicate = rateLimitedResponsePredicate;
			UseClientPolicyOptions(httpClientBuilder, clientPolicyOptions, circuitBreakerEnabled);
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

	internal static IHttpClientBuilder UseClientPolicyOptions(
		IHttpClientBuilder httpClientBuilder,
		ClientPolicyOptions options,
		Func<IServiceProvider, bool>? circuitBreakerEnabled = null)
	{
		bool useRetryAndBreaker = options.InitialRetryDelay != default;
		if (!useRetryAndBreaker && options.MaxParallelization <= 0 && options.Timeout == default) return httpClientBuilder;

		var isRateLimited = options.RateLimitedResponsePredicate ??= static m => m.StatusCode == HttpStatusCode.TooManyRequests;

		httpClientBuilder.AddResilienceHandler(ResilienceHandlerName, (pipeline, context) =>
		{
			var logger = context.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger(LoggerCategory) ?? NullLogger.Instance;
			var eventHandler = new SafePolicyEventHandler(context.ServiceProvider.GetRequiredService<IPolicyEventHandler>(), logger);

			if (useRetryAndBreaker)
			{
				if (options.MaxRetries > 0) pipeline.AddRetry(CreateRetryOptions(options, isRateLimited, eventHandler));

				var breaker = new ResiliencePipelineBuilder<HttpResponseMessage>()
					.AddCircuitBreaker(CreateCircuitBreakerOptions(options, isRateLimited, eventHandler))
					.Build();

				if (circuitBreakerEnabled == null)
					pipeline.AddPipeline(breaker);
				else
					pipeline.AddStrategy(_ => new ToggleStrategy(breaker, () => IsCircuitBreakerEnabled(circuitBreakerEnabled, context.ServiceProvider, logger)), new ToggleStrategyOptions());
			}

			if (options.MaxParallelization > 0)
				pipeline.AddRateLimiter(new RateLimiterStrategyOptions
				{
					DefaultRateLimiterOptions = new ConcurrencyLimiterOptions
					{
						PermitLimit = options.MaxParallelization,
						QueueLimit = Math.Max(0, options.MaxQueuingActions)
					},
					OnRejected = args => eventHandler.HandleEventAsync(PolicyEvent.BulkheadRejected, new PolicyEventArgs(args.Context.OperationKey), options)
				});

			if (options.Timeout != default)
				pipeline.AddTimeout(new TimeoutStrategyOptions
				{
					Timeout = options.Timeout,
					OnTimeout = args => eventHandler.HandleEventAsync(PolicyEvent.Timeout, new PolicyEventArgs(args.Context.OperationKey), options)
				});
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

	internal static void ValidateClientPolicyOptions(ClientPolicyOptions options, string path)
	{
		if (options.Timeout != default && (options.Timeout < MinimumTimeout || options.Timeout > MaximumDelay))
			throw new InvalidOperationException($"{path}:Timeout must be between {MinimumTimeout} and {MaximumDelay}, but was {options.Timeout}.");

		if (options.InitialRetryDelay != default && (options.InitialRetryDelay < TimeSpan.Zero || options.InitialRetryDelay > MaximumDelay))
			throw new InvalidOperationException($"{path}:InitialRetryDelay must be between {TimeSpan.Zero} and {MaximumDelay}, but was {options.InitialRetryDelay}.");
	}

	// Two resilience handlers on one client multiply retries (MaxRetries 3 becomes 16 calls), so a second call is refused.
	private static void RegisterClientName(IHttpClientBuilder httpClientBuilder)
	{
		var registered = httpClientBuilder.Services
			.Select(d => d.ImplementationInstance)
			.OfType<ApiClientNames>()
			.FirstOrDefault();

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

	private static RetryStrategyOptions<HttpResponseMessage> CreateRetryOptions(
		ClientPolicyOptions options,
		Func<HttpResponseMessage, bool> isRateLimited,
		IPolicyEventHandler eventHandler) =>
		new()
		{
			MaxRetryAttempts = options.MaxRetries,
			Delay = options.InitialRetryDelay,
			BackoffType = DelayBackoffType.Exponential,
			UseJitter = false,
			DelayGenerator = args => new ValueTask<TimeSpan?>(GetRetryAfter(args.Outcome.Result)),
			ShouldHandle = args => new ValueTask<bool>(
				args.Outcome.Exception is BrokenCircuitException or TimeoutRejectedException ||
				(args.Outcome.Result != null && isRateLimited(args.Outcome.Result))),
			OnRetry = args =>
			{
				var properties = args.Context.Properties;
				if (!properties.TryGetValue(FirstOutcomeKey, out var first))
				{
					first = args.Outcome;
					properties.Set(FirstOutcomeKey, first);
				}

				return eventHandler.HandleEventAsync(PolicyEvent.WaitRetry, new PolicyEventArgs(args.Context.OperationKey, args.AttemptNumber + 1, first), options);
			}
		};

	// null falls back to the exponential backoff.
	internal static TimeSpan? GetRetryAfter(HttpResponseMessage? response)
	{
		var retryAfter = response?.Headers.RetryAfter;
		var delay = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow;
		if (delay == null) return null;

		return delay < TimeSpan.Zero ? TimeSpan.Zero : delay > MaximumDelay ? MaximumDelay : delay;
	}

	// Polly v8 has no consecutive-failure breaker; a 100% failure ratio over ExceptionsAllowedBeforeBreaking calls is the closest match.
	private static CircuitBreakerStrategyOptions<HttpResponseMessage> CreateCircuitBreakerOptions(
		ClientPolicyOptions options,
		Func<HttpResponseMessage, bool> isRateLimited,
		IPolicyEventHandler eventHandler) =>
		new()
		{
			FailureRatio = 1.0,
			MinimumThroughput = Math.Max(2, options.ExceptionsAllowedBeforeBreaking),
			BreakDuration = options.InitialRetryDelay < MinimumBreakDuration ? MinimumBreakDuration : options.InitialRetryDelay,
			ShouldHandle = args => new ValueTask<bool>(
				args.Outcome.Exception is HttpRequestException ||
				(args.Outcome.Result != null && isRateLimited(args.Outcome.Result))),
			OnOpened = args => eventHandler.HandleEventAsync(PolicyEvent.CircuitBroken, new PolicyEventArgs(args.Context.OperationKey, Outcome: args.Outcome), options),
			OnClosed = args => eventHandler.HandleEventAsync(PolicyEvent.CircuitClosed, new PolicyEventArgs(args.Context.OperationKey, Outcome: args.Outcome), options),
			OnHalfOpened = args => eventHandler.HandleEventAsync(PolicyEvent.CircuitHalfOpen, new PolicyEventArgs(args.Context.OperationKey), options)
		};

	private sealed class ApiClientNames
	{
		private readonly HashSet<string> _names = new(StringComparer.Ordinal);

		public bool Add(string name)
		{
			lock (_names) return _names.Add(name);
		}
	}
}
