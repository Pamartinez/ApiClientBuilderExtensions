using System;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net.Http;
using HttpClient.API.Extensions;
using HttpClient.API.Extensions.Metrics;
using HttpClient.API.Extensions.Resilience;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
///     Extension methods for <see cref="IServiceCollection"/> to register API clients configured from <see cref="IConfiguration"/>.
/// </summary>
public static class IServiceCollectionExtensions
{
	/// <summary>
	///     Registers a typed client and configures it from <see cref="IConfiguration"/>, the same as
	///     <c>AddHttpClient&lt;TClient, TImplementation&gt;().AddApiClient(configuration)</c>.
	/// </summary>
	/// <typeparam name="TClient">The client interface that is injected.</typeparam>
	/// <typeparam name="TImplementation">The client implementation, which receives the configured <see cref="System.Net.Http.HttpClient"/>.</typeparam>
	/// <param name="services">The service collection.</param>
	/// <param name="configuration">
	///     The configuration for the client. The <c>Client</c> section is bound to <see cref="ClientOptions"/>
	///     and the <c>Resilience</c> section to <see cref="ResilienceOptions"/>.
	/// </param>
	/// <param name="configureClient">
	///     Optionally configures the <see cref="System.Net.Http.HttpClient"/>, for example default headers. Runs after the <c>Client</c> section is applied,
	///     so values set here override it.
	/// </param>
	/// <param name="rateLimitedResponsePredicate">See <see cref="IHttpClientBuilderExtensions.AddApiClient"/>.</param>
	/// <param name="circuitBreakerEnabled">See <see cref="IHttpClientBuilderExtensions.AddApiClient"/>.</param>
	/// <returns>The <see cref="IHttpClientBuilder"/>, to add more handlers such as <see cref="IHttpClientBuilderExtensions.AddResponseLogging{T}"/>.</returns>
	/// <example>
	///     <code>
	///     services.AddApiClient&lt;IOrdersClient, OrdersClient&gt;(configuration.GetSection("OrdersApi"), http =>
	///     {
	///         http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
	///     });
	///     </code>
	/// </example>
	public static IHttpClientBuilder AddApiClient<TClient, TImplementation>(
		this IServiceCollection services,
		IConfiguration configuration,
		Action<System.Net.Http.HttpClient>? configureClient = null,
		Func<HttpResponseMessage, bool>? rateLimitedResponsePredicate = null,
		Func<IServiceProvider, bool>? circuitBreakerEnabled = null)
		where TClient : class
		where TImplementation : class, TClient
	{
		ArgumentNullException.ThrowIfNull(services);

		var builder = services.AddHttpClient<TClient, TImplementation>()
			.AddApiClient(configuration, rateLimitedResponsePredicate, circuitBreakerEnabled);

		if (configureClient != null) builder.ConfigureHttpClient(configureClient);

		return builder;
	}

	/// <summary>
	///     Sets shared <c>Resilience</c> settings for every client added afterwards with <c>AddApiClient</c>.
	///     A client's own <c>Resilience</c> section is laid over them value by value, and <c>"Enabled": false</c> turns off a shared strategy.
	/// </summary>
	/// <param name="services">The service collection.</param>
	/// <param name="resilienceSection">The shared settings, shaped like a client's <c>Resilience</c> section.</param>
	/// <returns>The <see cref="IServiceCollection"/> for method chaining.</returns>
	/// <exception cref="InvalidOperationException">It was already called, or <c>AddApiClient</c> ran before it.</exception>
	/// <example>
	///     <code>
	///     services.AddApiClientDefaults(configuration.GetSection("Resilience"));
	///     services.AddApiClient&lt;IOrdersClient, OrdersClient&gt;(configuration.GetSection("OrdersApi"));
	///     </code>
	/// </example>
	public static IServiceCollection AddApiClientDefaults(this IServiceCollection services, IConfiguration resilienceSection)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(resilienceSection);

		// Clients read their settings when AddApiClient runs, so later defaults would be silently ignored.
		if (ApiClientNames.Find(services)?.Count > 0)
			throw new InvalidOperationException("AddApiClientDefaults must be called before AddApiClient.");
		if (ApiClientDefaults.Find(services) != null)
			throw new InvalidOperationException("AddApiClientDefaults was already called.");

		var values = resilienceSection.AsEnumerable(makePathsRelative: true)
			.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

		services.AddSingleton(new ApiClientDefaults(values));
		return services;
	}

	/// <summary>
	///     Registers <see cref="DiagnosticsApiClientMetrics"/> as the <see cref="IApiClientMetrics"/>, which turns on resilience
	///     metrics and logs for every client whose <c>Resilience:MetricsPrefix</c> is set.
	///     Does nothing if an <see cref="IApiClientMetrics"/> is already registered.
	/// </summary>
	/// <param name="services">The service collection.</param>
	/// <returns>The <see cref="IServiceCollection"/> for method chaining.</returns>
	public static IServiceCollection AddApiClientMetrics(this IServiceCollection services)
	{
		ArgumentNullException.ThrowIfNull(services);

		services.TryAddSingleton<IApiClientMetrics>(sp => new DiagnosticsApiClientMetrics(sp.GetService<IMeterFactory>()));
		return services;
	}
}
