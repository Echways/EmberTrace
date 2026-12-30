# Hosting integration (ASP.NET Core)

[English](README.md) · [Русский](README.ru.md) · [Documentation](../../README.md)

`EmberTrace.Extensions.Hosting` turns the flight recorder into something you configure instead of
something you code: the session follows the host lifetime, every request becomes a scope and a flow,
and a guarded endpoint hands you the last N seconds as a file.

```bash
dotnet add package EmberTrace.Extensions.Hosting
```

The package framework-references `Microsoft.AspNetCore.App`, so it belongs in web applications. A
worker service can use it too, but it will then require the ASP.NET Core runtime.

## Wiring

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEmberTrace();

var app = builder.Build();

app.UseRouting();
app.UseEmberTrace();
app.MapEmberTraceDump();

app.Run();
```

`UseEmberTrace()` must come **after** `UseRouting()`. Routing is what attaches the endpoint to the
request, and the endpoint is where the route pattern comes from. Placed earlier, the middleware still
works, but every request is recorded as `HTTP GET` instead of `GET /orders/{id}`.

`AddEmberTrace()` binds the `EmberTrace` section, registers the recorder and a hosted service, and
validates the configuration at startup. Alternative forms:

```csharp
builder.Services.AddEmberTrace(options => options.MaxRetentionWindow = TimeSpan.FromSeconds(60));
builder.Services.AddEmberTrace("Tracing");
builder.Services.AddEmberTrace(builder.Configuration.GetSection("Tracing"));
```

## Configuration

```json
{
  "EmberTrace": {
    "Enabled": true,
    "ChunkCapacity": 4096,
    "MaxTotalEvents": 0,
    "MaxTotalChunks": 1024,
    "MaxRetentionWindow": "00:00:30",
    "OverflowPolicy": "DropOldest",
    "EnableRuntimeMetadata": true,
    "RuntimeCounters": "Gc, Memory",
    "RuntimeCounterInterval": "00:00:00.050",
    "SampleEveryNGlobal": 0,
    "MaxEventsPerSecond": 0,
    "EnabledCategories": [],
    "DisabledCategories": [],
    "ShutdownDumpDirectory": null,
    "Requests": {
      "Enabled": true,
      "UseRoutePattern": true,
      "RecordFlow": true,
      "Category": "Http",
      "MaxTrackedRoutes": 1024,
      "IgnoredPaths": [ "/health", "/healthz", "/embertrace" ]
    },
    "Dump": {
      "Enabled": false,
      "Path": "/embertrace/dump",
      "ApiKey": null,
      "AuthorizationPolicy": null,
      "RestrictToLoopback": true,
      "AllowAnonymous": false,
      "Window": "00:00:10",
      "MaxWindow": "00:05:00",
      "FileNamePrefix": "embertrace"
    },
    "SlowRequests": {
      "Enabled": false,
      "Threshold": "00:00:01",
      "Window": "00:00:10",
      "Cooldown": "00:01:00",
      "Directory": null
    }
  }
}
```

The defaults are flight-recorder defaults: `DropOldest` with a 30-second retention window and a
1024-chunk cap. `MaxRetentionWindow` only works with `DropOldest`; any other policy fails validation at
startup with an explicit message rather than throwing from `Tracer.Start`.

The defaults bound the recorder at `1024 × 4096` events — about 4.2 million events, 134 MB.

Categories are configured by name and hashed into ids the same way `Tracer.CategoryId` does, so
`"EnabledCategories": [ "Http" ]` records requests and nothing else.

## What the middleware records

For each request that is not on `IgnoredPaths` and not addressed to the dump endpoint's `Path`:

- an async scope named `"{METHOD} {route pattern}"`, e.g. `GET /orders/{id}`; ids are bounded by
  `MaxTrackedRoutes`, and once that cap is reached new routes collapse onto `HTTP {METHOD}`;
- a flow that starts before the pipeline and ends after it. When `Activity.Current` is a W3C activity,
  the flow id is derived from its trace id, so the same flow id identifies that request in every
  service that took part in the distributed trace.
  In Perfetto both ends show up as zero-duration markers named after the request, on the threads that
  started and finished it, with the arrow between them.

The flow id is published on the request:

```csharp
using EmberTrace.Extensions.Hosting.Http;

app.MapGet("/orders/{id:int}", async (int id, HttpContext context) =>
{
    var flowId = context.GetEmberTraceFlowId();
    await Task.Run(() =>
    {
        Tracer.FlowStep(Tracer.Id("Orders.Background"), flowId);
    });

    return Results.Ok(id);
});
```

![A `format=chrome` dump in Perfetto: request scopes, `Orders.Load`, a slow `Orders.Slow` and the runtime counters](../../assets/hosting-request-dump.png)

## The dump endpoint

`MapEmberTraceDump()` exposes `GET /embertrace/dump`. It is **disabled by default** and refuses to
start unenforced: with `Dump:Enabled` set, the configuration must also carry an `ApiKey`, an
`AuthorizationPolicy`, `RestrictToLoopback` (the default), or an explicit `AllowAnonymous`.

```bash
curl -OJ "http://localhost:5080/embertrace/dump?window=10"
curl -H "X-EmberTrace-Key: $KEY" "http://localhost:5080/embertrace/dump?window=00:00:30&format=chrome" > trace.json
```

- `window` accepts seconds (`10`) or a `TimeSpan` (`00:00:30`), and is clamped to `Dump:MaxWindow`.
  `window=0` means "everything the buffer holds".
- `format` is `ember` (default, binary, readable with `TraceFormat.Read`), `chrome` (Chrome Trace JSON, openable in
  Perfetto) or `collapsed` (collapsed stacks for speedscope and other flame-graph viewers).
- Responses carry `X-EmberTrace-Events` and `X-EmberTrace-Dropped`.

Status codes: `404` when disabled or when the caller fails the loopback restriction — the endpoint
does not advertise itself; `401` on a missing or wrong key; `503` when no session is running; `400`
for an unknown `format`.

Behind a reverse proxy the socket address can identify the proxy itself. Configure trusted proxies and process `X-Forwarded-For` before the dump route. With `RestrictToLoopback`, any remaining `Forwarded` or `X-Forwarded-For` header blocks the request. Require a key or authorization policy for remote access. Changing `Path` or `AuthorizationPolicy` disables the route with 404 until restart.

To sit behind your own authentication instead:

```json
"Dump": { "Enabled": true, "RestrictToLoopback": false, "AuthorizationPolicy": "Diagnostics" }
```

The policy is applied as an endpoint convention, exactly as `RequireAuthorization("Diagnostics")`
would be.

## Slow request capture

With `SlowRequests:Enabled`, a request that runs longer than `Threshold` makes EmberTrace write a snapshot of the
flight recorder to `Directory` as `{prefix}-slow-{timestamp}.ember`. The snapshot covers the last `Window`, stretched
when needed to reach the request start. A zero `Window` takes the whole buffer. Evicted or sampled-out events cannot be recovered.
Requests that throw count too. A written capture opens a `Cooldown` of at least one millisecond during which further
slow requests are ignored, so a latency incident produces one file, not thousands; a capture that found nothing to
write, or failed, does not open one. Captures run on the thread pool one at a time: the slow request is not delayed
further, a failed write is logged, never thrown, and graceful shutdown waits for a capture in progress. Request
recording must stay enabled.

## Session lifetime

The hosted service starts the session on host start and stops it on host stop. If a session is
already running — a test host, a second in-process host, or application code that called
`Tracer.Start` itself — EmberTrace logs a warning, attaches to it, and does **not** stop it on
shutdown. Ownership is what decides who calls `Tracer.Stop`.

Set `ShutdownDumpDirectory` to have the final session written there as
`{prefix}-shutdown-{timestamp}.ember` during graceful shutdown. A failed write is logged, never
thrown.

## See also

- [Flight recorder (live snapshots)](../flight-recorder/README.md)
- [Runtime counters](../runtime-counters/README.md)
- [Binary session format (.ember)](../format/README.md)
