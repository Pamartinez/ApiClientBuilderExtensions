using System;
using System.Diagnostics.Metrics;
using System.Net.Http;
using ApiClientBuilderExtensions;
using ApiClientBuilderExtensions.Metrics;
using ApiClientBuilderExtensions.Resilience;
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
	/// <typeparam name="TImplementation">The client implementation, which receives the configured <see cref="HttpClient"/>.</typeparam>
	/// <param name="services">The service collection.</param>
	/// <param name="configuration">
	///     The configuration for the client. The <c>Client</c> section is bound to <see cref="ClientOptions"/>
	///     and the <c>ClientPolicy</c> section to <see cref="ClientPolicyOptions"/>.
	/// </param>
	/// <param name="configureClient">
	///     Optionally configures the <see cref="HttpClient"/>, for example default headers. Runs after the <c>Client</c> section is applied,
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
		Action<HttpClient>? configureClient = null,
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
	///     Registers <see cref="DiagnosticsApiClientMetrics"/> as the <see cref="IApiClientMetrics"/>, which turns on resilience
	///     metrics and logs for every client whose <c>ClientPolicy:MetricsPrefix</c> is set.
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
