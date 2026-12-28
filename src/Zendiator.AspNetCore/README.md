# Zendiator.AspNetCore 2.1

Generate ASP.NET Core Minimal API endpoints from typed Zendiator requests. Each `[MapPost]` route reads a JSON body, resolves the mediator from the request scope and passes `HttpContext.RequestAborted` to `SendAsync`.

## Expose a POST endpoint

Use a .NET 10 or .NET 11 web project. Add both packages to the project that calls `AddZendiator`.

```sh
dotnet new web -n Totals -f net10.0
cd Totals
dotnet add package Zendiator --version 2.1.0
dotnet add package Zendiator.AspNetCore --version 2.1.0
```

Replace `Program.cs` with the following code.

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using Zendiator;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJson.Default));
builder.Services.AddZendiator();

var app = builder.Build();
app.MapZendiatorEndpoints();
app.Run();

[MapPost("/total")]
public sealed record Total(int Count, int Price) : IRequest<int>
{
    [Handler]
    public static ValueTask<int> HandleAsync(Total request, CancellationToken token)
        => new(request.Count * request.Price);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Total))]
[JsonSerializable(typeof(int))]
internal partial class ApiJson : JsonSerializerContext;
```

Start the app with `dotnet run --no-launch-profile --urls http://127.0.0.1:5098`. In another terminal, send a request. Expect HTTP 200 and the body `42`.

```sh
curl -i --json '{"count":6,"price":7}' http://127.0.0.1:5098/total
```

A result-free request returns 204. On .NET 11, response union cases ending in `Created`, `ValidationFailed` or `UnauthorizedError` map to 201, 400 or 403. The last two return Problem Details. Configure access control in ASP.NET Core.

[HTTP, outbox and Native AOT guide](https://github.com/Htkym/zendiator/blob/main/docs/aspnetcore.md) · [Runnable order API](https://github.com/Htkym/zendiator/blob/main/samples/Zendiator.Sample.Api/Program.cs)

## Bind a route or stream events

Use `MapGet` or `MapDelete` for route and query parameters. Use `MapPost`, `MapPut` or `MapPatch` for JSON. Apply `MapSse` to a stream request to flush one event per item. The generator also emits OpenAPI response metadata. Register all JSON body types before mapping the endpoints. [HTTP guide](https://github.com/Htkym/zendiator/blob/main/docs/aspnetcore.md)
