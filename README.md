# ApiClientBuilderExtensions

Configures an `HttpClient` from `IConfiguration`: base URL, timeout, and a Polly v8 resilience pipeline
(retry, circuit breaker, concurrency limiter, per-try timeout) built on `Microsoft.Extensions.Http.Resilience`.

It replaces the HTTP-client part of `ApiClientHelpers` and reads the same `Client` / `ClientPolicy` settings,
so existing appsettings keep working.

Targets `net8.0`, `net9.0` and `net10.0`. `Microsoft.Extensions.Http.Resilience` does not support .NET Framework.

## Install

Install the [NuGet package](https://www.nuget.org/packages/ApiClientBuilderExtensions):

```bash
dotnet add package ApiClientBuilderExtensions
```

## Usage

```csharp
services.AddApiClient<IOrdersClient, OrdersClient>(configuration.GetSection("OrdersApi"), http =>
{
    http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
});
```

The optional `configureClient` callback runs after the `Client` section is applied, so anything it sets overrides appsettings.
It's a shortcut for the two-step form, which still works for named clients or when you already have a builder:

```csharp
services.AddHttpClient<IOrdersClient, OrdersClient>()
    .AddApiClient(configuration.GetSection("OrdersApi"));
```

```json
{
  "OrdersApi": {
    "Client": {
      "BaseUrl": "https://orders.example.com/",
      "Timeout": "00:00:30"
    },
    "ClientPolicy": {
      "MaxRetries": 3,
      "InitialRetryDelay": "00:00:01",
      "ExceptionsAllowedBeforeBreaking": 5,
      "Timeout": "00:00:05",
      "MaxParallelization": 20,
      "MaxQueuingActions": 50,
      "MetricsPrefix": "OrdersApi"
    }
  }
}
```

Optional arguments:

- `rateLimitedResponsePredicate`: which responses are retried and count towards the circuit breaker. Defaults to HTTP 429.
- `circuitBreakerEnabled`: evaluated per request, for example from a launch toggle. When it returns false the circuit breaker is bypassed, even while open. If it throws, the breaker stays on and a warning is logged.

Call `AddApiClient` only once per client. A second call on the same client throws `InvalidOperationException`, because two pipelines would multiply retries (`MaxRetries: 3` became 16 calls). This includes chaining `.AddApiClient(...)` onto `services.AddApiClient<…>()`.

## Settings

| Setting | Effect |
| --- | --- |
| `Client:BaseUrl` | `HttpClient.BaseAddress` |
| `Client:Timeout` | `HttpClient.Timeout`, covering all retries of one call |
| `ClientPolicy:InitialRetryDelay` | Enables retry and circuit breaker. First retry delay, doubled for each later retry (no jitter), unless the response has a `Retry-After` header, which is used instead (capped at 1 day). Also the break duration (minimum 0.5s). |
| `ClientPolicy:MaxRetries` | Retries after a rate-limited response, an open circuit or a per-try timeout |
| `ClientPolicy:ExceptionsAllowedBeforeBreaking` | Failures (rate-limited responses or `HttpRequestException`) before the circuit opens |
| `ClientPolicy:Timeout` | Per-try timeout |
| `ClientPolicy:MaxParallelization` / `MaxQueuingActions` | Concurrency limit and queue size. Calls past both are rejected with `RateLimiterRejectedException`. |
| `ClientPolicy:MetricsPrefix` | Enables events and metrics. Leave empty to disable them. |

The pipeline runs, outermost first: retry, circuit breaker, concurrency limiter, per-try timeout.

Settings are checked when `AddApiClient` runs, so a bad value fails at startup with an `InvalidOperationException` naming the setting:

- `Client:BaseUrl` must be an absolute URL.
- `Client:Timeout` must be positive (or infinite, `-00:00:00.001`).
- `ClientPolicy:Timeout` must be between 10ms and 1 day.
- `ClientPolicy:InitialRetryDelay` must be between 0 and 1 day.

## Differences from ApiClientHelpers (Polly v7)

- The circuit breaker opens when every call in a 30-second window has failed and at least `ExceptionsAllowedBeforeBreaking` calls were made.
  Polly v8 needs at least 2 calls, so a value of 1 behaves as 2.
- The break duration has a 0.5s minimum.
- Bulkhead rejections throw `RateLimiterRejectedException` instead of `BulkheadRejectedException`, and timeouts throw Polly v8's `TimeoutRejectedException`.
- `IPolicyEventHandler` receives a `PolicyEventArgs` (operation key, retry number, outcome) instead of a Polly `Context`.
- The obsolete `*Millis` and `MaxRateLimitedRetries` settings are gone.
- `Retry-After` on a rate-limited response is honoured. The reference ignored it.
- An exception from the event handler or the circuit breaker toggle is logged and no longer fails the call.
- No Bridge authentication. Add it to the client separately.

## Metrics

Resilience metrics and logs are off until an `IApiClientMetrics` is registered. The built-in one reports through
`System.Diagnostics.Metrics` on a meter named `ApiClientBuilderExtensions`, so OpenTelemetry, `dotnet-counters`
or any other `MeterListener` can collect it:

```csharp
services.AddApiClientMetrics();
```

Then, for each client with `ClientPolicy:MetricsPrefix` set, `DefaultPolicyEventHandler` logs each event and records a gauge
with the same names as `ApiClientHelpers`: `{MetricsPrefix}.Polly.{Event}`, and
`{MetricsPrefix}.Polly.WaitRetry.{ExceptionType|StatusCode}.RT-{n}` for retries. Registration order doesn't matter.

To send metrics somewhere else, implement `IApiClientMetrics` (`Counter`, `Gauge`, `Timer`; tags as `key:value`) and register it
instead. For example, to forward to an existing metrics client:

```csharp
public sealed class MyMetricsAdapter(IMyMetricsClient client) : IApiClientMetrics
{
    public void Counter(string name, long value, params string[] tags) => client.Counter(name, value, tags);
    public void Gauge(string name, double value, params string[] tags) => client.Gauge(name, value, tags);
    public void Timer(string name, double milliseconds, params string[] tags) => client.Timer(name, milliseconds, tags);
}

services.AddSingleton<IApiClientMetrics, MyMetricsAdapter>();
```

Register your own `IPolicyEventHandler` to replace the event handling completely.
If the handler throws (for example, the metrics backend is down), the error is logged under the `ApiClientBuilderExtensions` category and the HTTP call carries on.

## Response logging

```csharp
services.AddApiClient<IOrdersClient, OrdersClient>(configuration.GetSection("OrdersApi"))
    .AddResponseLogging<OrdersClient>(); // LogLevel.Trace by default
```

This logs the request path and query, status code, duration and **full response body**, and only when that log level is enabled.
Bodies can contain sensitive data. Added after `AddApiClient` it logs every try, including retries. Added before it, you get one entry per call.

## Build

All dependencies come from nuget.org.

```
dotnet build -warnaserror
dotnet test
```
