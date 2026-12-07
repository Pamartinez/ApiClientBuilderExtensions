using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace ApiClientBuilderExtensions;

/// <summary>
///     Logs each request's path and query, status code, duration and full response body. Does nothing when <c>logLevel</c> is not enabled.
/// </summary>
/// <typeparam name="T">The logger category.</typeparam>
/// <remarks>The response body can hold sensitive data; keep the log level off in production unless that is acceptable.</remarks>
public class ResponseLoggingHandler<T> : DelegatingHandler
{
	private readonly ILogger<T> _logger;
	private readonly LogLevel _logLevel;

	/// <summary>
	///     Creates a handler that logs at <see cref="LogLevel.Trace"/>.
	/// </summary>
	/// <param name="logger">Where responses are logged.</param>
	public ResponseLoggingHandler(ILogger<T> logger) : this(logger, LogLevel.Trace)
	{
	}

	/// <summary>
	///     Creates a handler that logs at the given level.
	/// </summary>
	/// <param name="logger">Where responses are logged.</param>
	/// <param name="logLevel">The level to log at. Nothing is read or logged when it is not enabled.</param>
	public ResponseLoggingHandler(ILogger<T> logger, LogLevel logLevel)
	{
		_logger = logger;
		_logLevel = logLevel;
	}

	/// <inheritdoc/>
	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		if (!_logger.IsEnabled(_logLevel)) return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

		var stopwatch = Stopwatch.StartNew();
		var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

		string? responseContent = response.Content == null
			? null
			: await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

		_logger.Log(_logLevel, "Request: {RequestUriPathAndQuery}, Status: {StatusCode}, Millis: {durationMillis}, Response: {ResponseContent}",
			request.RequestUri?.PathAndQuery, (int) response.StatusCode, stopwatch.ElapsedMilliseconds, responseContent);

		return response;
	}
}
