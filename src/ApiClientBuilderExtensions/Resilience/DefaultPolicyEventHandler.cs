using System;
using System.Threading.Tasks;
using ApiClientBuilderExtensions.Metrics;
using Microsoft.Extensions.Logging;

namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Logs each event and reports it as a gauge named <c>{MetricsPrefix}.Polly.{event}</c>.
///     Does nothing when <see cref="ClientPolicyOptions.MetricsPrefix"/> is blank.
/// </summary>
public sealed class DefaultPolicyEventHandler : IPolicyEventHandler
{
	private readonly ILogger _logger;
	private readonly IApiClientMetrics _metrics;

	/// <summary>
	///     Creates the handler.
	/// </summary>
	/// <param name="logger">Where events are logged.</param>
	/// <param name="metrics">Where event gauges are recorded.</param>
	public DefaultPolicyEventHandler(ILogger<DefaultPolicyEventHandler> logger, IApiClientMetrics metrics)
	{
		_logger = logger;
		_metrics = metrics;
	}

	/// <inheritdoc/>
	public ValueTask HandleEventAsync(PolicyEvent evt, PolicyEventArgs args, ClientPolicyOptions clientPolicyOptions)
	{
		string? metricsPrefix = clientPolicyOptions.MetricsPrefix;
		if (string.IsNullOrWhiteSpace(metricsPrefix)) return default;

		string operationKey = args.OperationKey ?? "UnknownOperation";
		var response = args.Outcome?.Result;
		var exception = args.Outcome?.Exception;
		string method = response?.RequestMessage?.Method.Method ?? "UnknownMethod";
		string path = response?.RequestMessage?.RequestUri?.AbsolutePath ?? "UnknownPath";

		switch (evt)
		{
			case PolicyEvent.WaitRetry:
			{
				string? exceptionType = exception?.GetType().ToString();
				string? statusCode = response?.StatusCode.ToString();
				_metrics.Gauge($"{metricsPrefix}.Polly.{evt}.{exceptionType ?? statusCode}.RT-{args.RetryCount}", 1);
				_logger.LogWarning("Retrying operation {operation} (Attempt #{retryCount}) due to {reason}. Waiting before retry...", operationKey, args.RetryCount, exceptionType ?? $"HTTP {statusCode}");
				return default;
			}
			case PolicyEvent.CircuitBroken:
				_logger.LogError("Circuit breaker triggered for operation {operation}. Status: {statusCode}, Exception: {exception}, Method: {method}, Path: {path}", operationKey, response?.StatusCode.ToString() ?? string.Empty, exception?.Message, method, path);
				break;
			case PolicyEvent.CircuitClosed:
				if (args.Outcome != null)
					_logger.LogInformation("Circuit breaker closed for operation {operation}. Status: {statusCode}, Method: {method}, Path: {path}", operationKey, response?.StatusCode.ToString() ?? "UnknownStatus", method, path);
				else
					_logger.LogWarning("Circuit breaker closed for operation {operation}, but no result was available in context.", operationKey);
				break;
			case PolicyEvent.CircuitHalfOpen:
				_logger.LogInformation("Circuit breaker is in Half-Open state");
				break;
			case PolicyEvent.Timeout:
				_logger.LogWarning("Operation {operation} timed out after the configured timeout period.", operationKey);
				break;
			case PolicyEvent.BulkheadRejected:
				_logger.LogWarning("Operation {operation} was rejected by the bulkhead policy due to max parallelization limits.", operationKey);
				break;
			default:
				_logger.LogError("Unhandled event type {eventType}", Enum.GetName(typeof(PolicyEvent), evt));
				break;
		}

		_metrics.Gauge($"{metricsPrefix}.Polly.{evt}", 1);
		return default;
	}
}
