using System;

namespace ApiClientBuilderExtensions;

/// <summary>
///     Settings for the <see cref="System.Net.Http.HttpClient"/>, bound from the <c>Client</c> configuration section.
/// </summary>
public class ClientOptions
{
	/// <summary>
	///     The url for talking to the service.
	/// </summary>
	public string? BaseUrl { get; set; }

	/// <summary>
	///     The http client timeout. It is per client method call, not per http request,
	///     so when retries are configured it covers the time elapsed across all of them.
	/// </summary>
	public TimeSpan Timeout { get; set; }
}
