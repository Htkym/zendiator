# ASP.NET Core Minimal APIs, outbox replay and OpenTelemetry

[日本語](aspnetcore.ja.md) · [Order API source](../samples/Zendiator.Sample.Api/Program.cs) · [C# 15 unions](unions.md) · [Native AOT](release/known-limitations.md#native-aot)

## Run the order API

From the repository root, use the .NET 11 SDK to start the sample's loopback checks. The project uses the checkout by default.

```sh
dotnet run --project samples/Zendiator.Sample.Api -c Release -- --verify
```

Expect `PASS` with 1,004 activities and 1,004 measurements. The program replays one serialized order, checks three HTTP responses and sends another 1,000 requests. The reported time includes the client and loopback transport.

For a new .NET 10 web project, start with the [complete POST example](../src/Zendiator.AspNetCore/README.md). The order API below uses C# 15 to express its outcomes.

## Map a command to HTTP POST

Add `Zendiator` and `Zendiator.AspNetCore` 2.2.0 to the web project. The sample puts `[MapPost("/api/orders")]` on `CreateOrder : IRequest<OrderResult>`. The static handler receives the message, the injected `OrderIds` service and the request cancellation token.

```csharp
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0,
        OrderJson.Default.WithAddedModifier(IOutboxJson.Configure)));
builder.Services.AddSingleton<OrderIds>();
builder.Services.AddZendiator<Commerce>(c =>
{
    c.ScanHandlers<Commerce>();
    c.AddOpenMiddleware(typeof(PositiveQuantity<,>));
    c.UseOpenTelemetry();
});
await using var app = builder.Build();
app.MapZendiatorEndpoints();
```

Map each HTTP method and path pair once. The generated endpoint reads the JSON body and calls `SendAsync` in the HTTP request scope. The sample's `PositiveQuantity<,>` middleware rejects quantities below one before the handler assigns an ID.

| Request body | Union case | HTTP response |
| --- | --- | --- |
| `{"sku":"one","quantity":1}` | `OrderCreated` | 201 and the created payload |
| `{"sku":"two","quantity":0}` | `ValidationFailed` | 400 and Problem Details |
| `{"sku":"blocked","quantity":1}` | `UnauthorizedError` | 403 and Problem Details |

A missing or malformed JSON body produces 400. A non-JSON content type produces 415. Configure authentication and authorization separately in ASP.NET Core.

## Choose a method and response

`[MapGet]` and `[MapDelete]` bind public constructor parameters from route values first, then query parameters. Use strings, enums, `IParsable<T>` or nullable types. Missing required or invalid values produce 400. `[MapPost]`, `[MapPut]` and `[MapPatch]` read JSON bodies. `[MapSse]` maps a GET stream and flushes each JSON item as a `text/event-stream` frame. See [keyed progress events](../tests/Zendiator.V2.Tests/HttpTests.cs).

Select a named composition with `app.MapZendiatorEndpoints<TComposition>()`. Configure the JSON context for input bodies and success payloads before mapping. Mapping resolves their metadata once. Generated OpenAPI metadata describes accepted input and union responses, including validation short circuits.

`IValidationErrors.Errors` produces a 400 validation problem. For other payloads, `[HttpStatus(code)]` takes precedence over the type suffix.

| Type suffix | HTTP |
| --- | --- |
| `Created` | 201 |
| `NoContent` | 204 |
| `ValidationFailed` | 400 |
| `Unauthorized` | 401 |
| `UnauthorizedError`, `Forbidden`, `ForbiddenError` | 403 |
| `NotFound`, `NotFoundError` | 404 |
| `Conflict`, `ConflictError` | 409 |
| Other payload / no result | 200 / 204 |

## Group endpoints and apply authorization

After configuring authentication and the `orders` policy in ASP.NET Core, replace the sample's mapping call with this one.

```csharp
app.MapGroup("/v1")
    .MapZendiatorEndpoints<Commerce>()
    .RequireAuthorization("orders");
```

The request now maps to `POST /v1/api/orders`. Both mapping overloads return the same `RouteGroupBuilder` when called on a group. Group conventions apply to every endpoint in the group.

The generator copies `[Authorize]`, `[AllowAnonymous]`, `[Tags]` and supported OpenAPI metadata from the request, handler class and handler method. Review [anonymous access](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.builder.authorizationendpointconventionbuilderextensions.allowanonymous?view=aspnetcore-10.0) carefully. An endpoint with `[AllowAnonymous]` bypasses authorization checks, including the group policy. A 403 response from a handler represents an application outcome. Configure access checks separately.

To put the route on a handler method, use a [verb attribute](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.mvc.routing.httpmethodattribute?view=aspnetcore-10.0) from `Microsoft.AspNetCore.Mvc` with an explicit template. The generator recognizes `[HttpGet]`, `[HttpPost]`, `[HttpPut]`, `[HttpDelete]` and `[HttpPatch]` on static `[Handler]` methods and interface implementations. For example, use `[HttpPost("/api/orders")]` on `CreateOrder.HandleAsync` after removing `[MapPost]` from `CreateOrder`.

For multiple handlers on one route, keep their HTTP metadata consistent. See the [route group, authorization and SSE tests](../tests/Zendiator.V2.Tests/HttpTests.cs).

## Replay an outbox message

`GenerateRequestJsonPolymorphism` supplies JSON metadata for registered concrete requests. It does not store messages, manage a transaction or schedule retries. The sample round-trips JSON in memory. Production applications own storage, delivery and duplicate handling.

Use a partial base contract such as `IOutbox`. Implement it on `CreateOrder`. Add the base, every concrete command and the successful HTTP payload to a source-generated JSON context.

```csharp
[GenerateRequestJsonPolymorphism]
public partial interface IOutbox;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(IOutbox), GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(CreateOrder))]
[JsonSerializable(typeof(OrderCreated))]
public partial class OrderJson : JsonSerializerContext;
```

Use metadata mode for the base contract and attach `IOutboxJson.Configure` as shown above. Resolve serialization metadata from the configured options. In the sample, `JsonOptions` refers to `Microsoft.AspNetCore.Http.Json.JsonOptions` and `IZendiator` comes from `Orders.Generated.Commerce`.

```csharp
var options = app.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
var contract = (JsonTypeInfo<IOutbox>)options.GetTypeInfo(typeof(IOutbox));
var stored = JsonSerializer.Serialize<IOutbox>(new CreateOrder("one", 2), contract);
var message = JsonSerializer.Deserialize(stored, contract) ?? throw new InvalidDataException();
await using var scope = app.Services.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
var result = await mediator.SendObjectAsync(message);
```

The generated discriminator uses the concrete type's simple name. Two commands with the same name under one base conflict, even across namespaces. Migrate stored messages before renaming commands.

| Call | Behavior |
| --- | --- |
| `TrySendAsync(value, out var pending, token)` | Returns `false` for an unknown runtime type. On success, await `pending` once. |
| `SendObjectAsync(value, token)` | Dispatches a known request or throws `ArgumentException` for an unknown type. |

The generated dispatcher matches exact registered request types, including boxable synchronous requests. It excludes streams, notifications and ref structs. Passing value types through `object` may box them. Prefer [typed calls](dispatch.md) when the request type is known.

## Collect traces, metrics and logs

Call `c.UseOpenTelemetry()` during registration. Attach an activity listener to the `Zendiator` source. Without that listener, a meter subscription alone leaves dispatch instrumentation disabled.

| Signal | Name and value |
| --- | --- |
| Activity | `Zendiator.CreateOrder` for this route |
| Meter and histogram | `Zendiator`, `zendiator.request.duration` in seconds, tagged with `zendiator.route` |
| Structured log | Category `Zendiator`, Debug event `Dispatch` with `Route` and `ElapsedSeconds` when an `ILoggerFactory` is available |

The [sample](../samples/Zendiator.Sample.Api/Program.cs) attaches `ActivityListener` and `MeterListener` before the first request. Configure exporters in the host. See the [disabled-listener measurements](benchmarks/2.0.0/report.md#telemetry) for the cost without listeners.
