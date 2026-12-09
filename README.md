# HttpClient.API.Extensions

Configures an `HttpClient` from `IConfiguration`: base URL, timeout, and a Polly v8 resilience pipeline
(retry, circuit breaker, concurrency limiter, per-try timeout) built on `Microsoft.Extensions.Http.Resilience`.

It replaces the HTTP-client part of `ApiClientHelpers`.

> [!WARNING]
> **Version 2.0 has breaking changes from 1.x.** The `ClientPolicy` section is replaced by `Resilience`,
> `ClientPolicyOptions` by `ResilienceOptions`, and `IPolicyEventHandler` has a new signature.
> A 1.x config fails at startup until it is migrated. See [Breaking changes from 1.x](#breaking-changes-from-1x).

Targets `net8.0`, `net9.0` and `net10.0`. `Microsoft.Extensions.Http.Resilience` does not support .NET Framework.

## Install

Install the [NuGet package](https://www.nuget.org/packages/HttpClient.API.Extensions):

```bash
dotnet add package HttpClient.API.Extensions
```

The namespace `HttpClient.API.Extensions` makes `HttpClient` a top-level namespace, so in a project that references this package a bare `HttpClient` resolves to the namespace (error CS0118). Write `System.Net.Http.HttpClient`, or add an alias such as `using Http = System.Net.Http.HttpClient;`.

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
    "Resilience": {
      "MetricsPrefix": "OrdersApi",
      "Retry": {
        "MaxRetryAttempts": 3,
        "BackoffType": "Exponential",
        "UseJitter": false,
        "Delay": "00:00:01",
        "MaxDelay": "00:00:30"
      },
      "CircuitBreaker": {
        "FailureRatio": 0.5,
        "MinimumThroughput": 10,
        "SamplingDuration": "00:00:30",
        "BreakDuration": "00:00:30"
      },
      "Timeout": {
        "Timeout": "00:00:05"
      },
      "ConcurrencyLimiter": {
        "PermitLimit": 20,
        "QueueLimit": 50
      }
    }
  }
}
```

Optional arguments:

- `rateLimitedResponsePredicate`: which responses are retried and count towards the circuit breaker. Defaults to HTTP 429.
- `circuitBreakerEnabled`: evaluated per request, for example from a launch toggle. When it returns false the circuit breaker is bypassed, even while open. If it throws, the breaker stays on and a warning is logged.

Call `AddApiClient` only once per client. A second call on the same client throws `InvalidOperationException`, because two pipelines would multiply retries (`MaxRetryAttempts: 3` became 16 calls). This includes chaining `.AddApiClient(...)` onto `services.AddApiClient<…>()`.

## Settings

### Client

| Setting | Effect |
| --- | --- |
| `Client:BaseUrl` | `HttpClient.BaseAddress` |
| `Client:Timeout` | `HttpClient.Timeout`, covering all retries of one call |

### Resilience

Each strategy has its own object, and **an object turns its strategy on**: leave it out and that strategy isn't added.
Inside an object, the names are Polly's own, and anything you leave out keeps Polly's default.
`"Retry": {}` turns retries on with every default.

| Object | Settings (Polly's default) | Notes |
| --- | --- | --- |
| `Retry` | `MaxRetryAttempts` (3), `BackoffType` (`Constant`; or `Linear`, `Exponential`), `UseJitter` (false), `Delay` (2s), `MaxDelay` (none) | Retries a rate-limited response, an open circuit or a per-try timeout. A `Retry-After` header on the response replaces the backoff delay (capped at 1 day). |
| `CircuitBreaker` | `FailureRatio` (0.1), `MinimumThroughput` (100), `SamplingDuration` (30s), `BreakDuration` (5s) | Opens when at least `MinimumThroughput` calls in `SamplingDuration` were made and `FailureRatio` of them failed. Rate-limited responses and `HttpRequestException` count as failures. |
| `Timeout` | `Timeout` (30s) | Per try, so each retry gets its own timeout. |
| `ConcurrencyLimiter` | `PermitLimit` (required), `QueueLimit` (0), `QueueProcessingOrder` (`OldestFirst`) | Calls past both limits are rejected with `RateLimiterRejectedException`. |
| `MetricsPrefix` | (none) | A plain value, not an object. Turns on events and metrics; leave it out to disable them. |

Every strategy object also accepts `"Enabled": false`, which leaves that strategy out. That's mostly useful for turning off a
[shared setting](#shared-settings-for-all-clients) on one client.

The pipeline runs, outermost first: retry, circuit breaker, concurrency limiter, per-try timeout.

`Enabled` and the `circuitBreakerEnabled` argument do different jobs:

| | `"CircuitBreaker": { "Enabled": false }` | `circuitBreakerEnabled` in code |
| --- | --- | --- |
| Read | once, at startup | on every request |
| Effect | the client has no circuit breaker | the breaker is skipped for that request, even while open |
| Use for | a client that should never have one | a launch toggle you can flip while the app runs |

### Shared settings for all clients

Register shared settings once, before the clients. Each client uses them and lays its own `Resilience` values over them, value by value:

```csharp
services.AddApiClientDefaults(configuration.GetSection("Resilience"));
services.AddApiClient<IOrdersClient, OrdersClient>(configuration.GetSection("OrdersApi"));
services.AddApiClient<IInventoryClient, InventoryClient>(configuration.GetSection("InventoryApi"));
```

```json
{
  "Resilience": {
    "MetricsPrefix": "Apis",
    "Retry": { "MaxRetryAttempts": 3, "BackoffType": "Exponential", "Delay": "00:00:01" },
    "CircuitBreaker": { "FailureRatio": 0.5, "MinimumThroughput": 10, "BreakDuration": "00:00:15" },
    "Timeout": { "Timeout": "00:00:10" }
  },
  "OrdersApi": {
    "Client": { "BaseUrl": "https://orders.example.com/" },
    "Resilience": {
      "MetricsPrefix": "OrdersApi",
      "Retry": { "MaxRetryAttempts": 5 },
      "CircuitBreaker": { "Enabled": false },
      "ConcurrencyLimiter": { "PermitLimit": 20, "QueueLimit": 50 }
    }
  },
  "InventoryApi": {
    "Client": { "BaseUrl": "https://inventory.example.com/" }
  }
}
```

| | OrdersApi | InventoryApi |
| --- | --- | --- |
| `MetricsPrefix` | `OrdersApi` | `Apis` |
| Retry | 5 attempts, exponential, 1s | 3 attempts, exponential, 1s |
| Circuit breaker | off | ratio 0.5, 10 calls, 15s break |
| Timeout | 10s | 10s |
| Concurrency limiter | 20 at a time, 50 queued | off |

`AddApiClientDefaults` throws if it's called twice or after an `AddApiClient`, since those clients have already read their settings.

### Startup checks

Settings are checked when `AddApiClient` runs, after the shared settings are merged in. A bad value fails at startup with an
`InvalidOperationException` that names the client's path, for example `OrdersApi:Resilience:Retry: ...`:

- `Client:BaseUrl` must be an absolute URL, and `Client:Timeout` positive (or infinite, `-00:00:00.001`).
- `Retry`, `CircuitBreaker` and `Timeout` use Polly's own limits, for example `MaxRetryAttempts` at least 1,
  `FailureRatio` between 0 and 1, `MinimumThroughput` at least 2, `SamplingDuration`/`BreakDuration` between 0.5s and 1 day,
  and `Timeout` between 10ms and 1 day.
- `ConcurrencyLimiter:PermitLimit` must be above 0, and `QueueLimit` 0 or more.
- `Enabled` must be `true` or `false`.
- A leftover `ClientPolicy` section throws, so a 1.x config can't silently lose its resilience settings.

## Breaking changes from 1.x

Upgrading from 1.x to 2.0 needs changes to your configuration, and to your code if it uses the types below.

### Code

| 1.x | 2.0 |
| --- | --- |
| Package `ApiClientBuilderExtensions` | Package `HttpClient.API.Extensions` |
| Namespace `ApiClientBuilderExtensions` | Namespace `HttpClient.API.Extensions` |
| Meter and log category `ApiClientBuilderExtensions` | `HttpClient.API.Extensions` |
| `ClientPolicyOptions` | `ResilienceOptions`, which holds Polly's own `RetryStrategyOptions`, `CircuitBreakerStrategyOptions`, `TimeoutStrategyOptions` and `ConcurrencyLimiterOptions` |
| `IPolicyEventHandler.HandleEventAsync(PolicyEvent, PolicyEventArgs, ClientPolicyOptions)` | `HandleEventAsync(PolicyEvent, PolicyEventArgs, ResilienceOptions)` |

A custom `IPolicyEventHandler` must change its parameter type; it can still read `MetricsPrefix` from it.

### Configuration

Rename `ClientPolicy` to `Resilience` and move the values into the strategy objects. A leftover `ClientPolicy` section throws at startup:

| 1.x (`ClientPolicy:...`) | 2.0 (`Resilience:...`) |
| --- | --- |
| `MaxRetries` | `Retry:MaxRetryAttempts` |
| `InitialRetryDelay` | `Retry:Delay`, plus `Retry:BackoffType: Exponential` for the same doubling |
| `ExceptionsAllowedBeforeBreaking` | `CircuitBreaker:MinimumThroughput` (at least 2), plus `CircuitBreaker:FailureRatio: 1` |
| (`InitialRetryDelay`, as the break duration) | `CircuitBreaker:BreakDuration` |
| `Timeout` | `Timeout:Timeout` |
| `MaxParallelization` | `ConcurrencyLimiter:PermitLimit` |
| `MaxQueuingActions` | `ConcurrencyLimiter:QueueLimit` |
| `MetricsPrefix` | `MetricsPrefix` |

### Behaviour

- `InitialRetryDelay` used to turn on both retry and the circuit breaker. Now each needs its own object; write `CircuitBreaker` to keep the breaker.
- Left-out values now use Polly's defaults. The 1.x breaker opened only when every call failed; to keep that, set `FailureRatio: 1` and `MinimumThroughput` to your old `ExceptionsAllowedBeforeBreaking`.
- Negative `MaxRetries` or `MaxQueuingActions` used to count as 0. Out-of-range values now fail at startup.

## Differences from ApiClientHelpers (Polly v7)

- The circuit breaker uses Polly v8's failure ratio over a time window instead of counting consecutive failures. `FailureRatio: 1` is the closest match, and `MinimumThroughput` must be at least 2.
- The break duration has a 0.5s minimum.
- Bulkhead rejections throw `RateLimiterRejectedException` instead of `BulkheadRejectedException`, and timeouts throw Polly v8's `TimeoutRejectedException`.
- `IPolicyEventHandler` receives a `PolicyEventArgs` (operation key, retry number, outcome) instead of a Polly `Context`.
- The obsolete `*Millis` and `MaxRateLimitedRetries` settings are gone.
- `Retry-After` on a rate-limited response is honoured. The reference ignored it.
- An exception from the event handler or the circuit breaker toggle is logged and no longer fails the call.
- No Bridge authentication. Add it to the client separately.

## Metrics

Resilience metrics and logs are off until an `IApiClientMetrics` is registered. The built-in one reports through
`System.Diagnostics.Metrics` on a meter named `HttpClient.API.Extensions`, so OpenTelemetry, `dotnet-counters`
or any other `MeterListener` can collect it:

```csharp
services.AddApiClientMetrics();
```

Then, for each client with `Resilience:MetricsPrefix` set, `DefaultPolicyEventHandler` logs each event and records a gauge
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
If the handler throws (for example, the metrics backend is down), the error is logged under the `HttpClient.API.Extensions` category and the HTTP call carries on.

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
