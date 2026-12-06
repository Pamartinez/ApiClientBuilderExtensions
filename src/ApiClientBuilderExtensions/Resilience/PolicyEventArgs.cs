using System.Net.Http;
using Polly;

namespace ApiClientBuilderExtensions.Resilience;

/// <summary>
///     Details of a <see cref="PolicyEvent"/>.
/// </summary>
/// <param name="OperationKey">The <see cref="ResilienceContext.OperationKey"/>, when the caller set one.</param>
/// <param name="RetryCount">The 1-based retry number, for <see cref="PolicyEvent.WaitRetry"/> only.</param>
/// <param name="Outcome">
///     The result or exception that triggered the event. For <see cref="PolicyEvent.WaitRetry"/> this is the first failure of the call, not the latest.
/// </param>
public sealed record PolicyEventArgs(string? OperationKey, int? RetryCount = null, Outcome<HttpResponseMessage>? Outcome = null);
