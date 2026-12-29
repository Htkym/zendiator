# Zendiator.Abstractions 2.2

Use this package in a .NET 10 or .NET 11 class library that defines shared CQRS contracts or implements handlers. It supplies C# interfaces and attributes. The application that calls `AddZendiator` needs the [Zendiator runtime and source generator](https://www.nuget.org/packages/Zendiator).

```sh
dotnet add package Zendiator.Abstractions --version 2.2.0
```

## Define a query and its handler

```csharp
using Zendiator;

public sealed record LineTotal(int Quantity, decimal Price) : IQuery<decimal>;

[Handler]
public sealed class CalculateTotal : IQueryHandler<LineTotal, decimal>
{
    public ValueTask<decimal> HandleAsync(LineTotal query, CancellationToken token)
        => new(query.Quantity * query.Price);
}
```

The host references the handler assembly and calls `services.AddZendiator(c => c.ScanHandlers<CalculateTotal>())`. Send `new LineTotal(3, 4m)` with `SendAsync` to get `12m`.

## Choose a message contract

| Message | Handler contract | Generated call |
| --- | --- | --- |
| `IRequest<T>` | `IRequestHandler<TRequest, T>` | `SendAsync` |
| `IRequest` | `IRequestHandler<TRequest>` | `SendAsync` |
| `ISyncRequest<T>` | `ISyncRequestHandler<TRequest, T>` | `Send` |
| `IMultiRequest<T>` | One `IRequestHandler<TRequest, T>` per result | `SendAllAsync` |
| `INotification` | `INotificationHandler<T>` or `ISyncNotificationHandler<T>` | `PublishAsync` or synchronous `Publish` |
| `IStreamRequest<T>` | `IStreamHandler<TRequest, T>` | `StreamAsync` |

Match the major and minor versions of `Zendiator` and `Zendiator.Abstractions`. Rebuild both projects when upgrading from 1.x.

[Multi-project example](https://github.com/Htkym/zendiator/blob/main/samples/Zendiator.Sample.Host/DependencyInjection.cs) · [Contract reference](https://github.com/Htkym/zendiator/blob/main/docs/dispatch.md) · [Migration](https://github.com/Htkym/zendiator/blob/main/docs/upgrading.md)

## Share a generated request union

The `InlineUnion` attribute accepts two to eight disjoint public case types. If your library declares a union such as `[InlineUnion<Add, Remove, Rename>]`, install [Zendiator](https://www.nuget.org/packages/Zendiator) in that project so its source generator runs there. For application-local unions, call `GenerateRequestUnion` in the host. [Request union guide](https://github.com/Htkym/zendiator/blob/main/docs/unions.md)

## Additional contracts

Return `Cascaded<TResponse,TMessage>` or `Cascaded<TResponse,TFirst,TSecond>` for ordered follow-up work. The host can implement `IOutboxSink` for durable messages. Use `IValidationErrors` to expose field errors. [Pipeline guide](https://github.com/Htkym/zendiator/blob/main/docs/pipelines.md)
