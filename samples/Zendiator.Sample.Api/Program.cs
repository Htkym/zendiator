using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Zendiator;
using Orders;
using Orders.Generated.Commerce;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

var check = args.Contains("--verify");
var builder = WebApplication.CreateSlimBuilder(args);
if (check)
{
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
}
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, OrderJson.Default.WithAddedModifier(IOutboxJson.Configure)));
builder.Services.AddSingleton<OrderIds>();
builder.Services.AddZendiator<Commerce>(c =>
{
    c.ScanHandlers<Commerce>();
    c.AddOpenMiddleware(typeof(PositiveQuantity<,>));
    c.UseOpenTelemetry();
});
await using var app = builder.Build();
app.MapZendiatorEndpoints();
if (!check)
{
    await app.RunAsync();
    return;
}

int activities = 0, samples = 0;
using var activitiesListener = new ActivityListener
{
    ShouldListenTo = source => source.Name == ZendiatorTelemetry.Name,
    Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
    ActivityStopped = activity =>
    {
        if (activity.OperationName == "Zendiator.CreateOrder")
            Interlocked.Increment(ref activities);
    }
};
ActivitySource.AddActivityListener(activitiesListener);
using var meters = new MeterListener();
meters.InstrumentPublished = static (instrument, listener) =>
{
    if (instrument.Name == "zendiator.request.duration")
        listener.EnableMeasurementEvents(instrument);
};
meters.SetMeasurementEventCallback<double>((instrument, value, tags, state) =>
{
    if (value >= 0 && tags.Length == 1 && Equals(tags[0].Value, "Zendiator.CreateOrder"))
        Interlocked.Increment(ref samples);
});
meters.Start();
await app.StartAsync();
try
{
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var options = app.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
    var contract = (JsonTypeInfo<IOutbox>)options.GetTypeInfo(typeof(IOutbox));
    var stored = JsonSerializer.Serialize<IOutbox>(new CreateOrder("one", 2), contract);
    var message = JsonSerializer.Deserialize(stored, contract) ?? throw new InvalidDataException();
    await using var scope = app.Services.CreateAsyncScope();
    var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
    if (await mediator.SendObjectAsync(message) is not OrderResult { Value: OrderCreated { Id: 1 } })
        throw new InvalidOperationException("Outbox replay failed.");
    foreach (var (command, status) in new[] { (new CreateOrder("one", 1), 201), (new CreateOrder("two", 0), 400), (new CreateOrder("blocked", 1), 403) })
    {
        using var response = await client.PostAsJsonAsync("/api/orders", command, OrderJson.Default.CreateOrder);
        var payload = await response.Content.ReadAsStringAsync();
        if ((int)response.StatusCode != status || status == 400 && response.Content.Headers.ContentType?.MediaType != "application/problem+json")
            throw new InvalidOperationException($"Expected {status}, got {response.StatusCode} {payload}");
    }
    if (app.Services.GetRequiredService<OrderIds>().Count != 2 || activities != 4 || samples != 4)
        throw new InvalidOperationException($"Handler, trace or histogram counts differ ({activities}, {samples}).");
    const int iterations = 1000;
    var elapsed = Stopwatch.StartNew();
    for (var i = 0; i < iterations; i++)
    {
        using var response = await client.PostAsJsonAsync("/api/orders", new CreateOrder("item", i + 1), OrderJson.Default.CreateOrder);
        if ((int)response.StatusCode != 201)
            throw new InvalidOperationException(response.StatusCode.ToString());
    }
    elapsed.Stop();
    if (activities != iterations + 4 || samples != iterations + 4 || app.Services.GetRequiredService<OrderIds>().Count != iterations + 2)
        throw new InvalidOperationException("A request did not complete every stage.");
    Console.WriteLine($"PASS outbox, value type middleware, 201/400/403, {activities} activities, {samples} measurements, {iterations} loopback requests in {elapsed.Elapsed.TotalMilliseconds:F2} ms");
}
finally
{
    await app.StopAsync();
}

namespace Orders
{
    [GenerateRequestJsonPolymorphism]
    public partial interface IOutbox;

    [ZendiatorComposition(EmitExecutionPlan = true)]
    public sealed class Commerce;

    public sealed class OrderIds
    {
        private int _count;
        public int Count => _count;
        public int Next() => Interlocked.Increment(ref _count);
    }

    [MapPost("/api/orders")]
    public readonly record struct CreateOrder(string Sku, int Quantity) : IRequest<OrderResult>, IOutbox, IQuantity
    {
        [Handler]
        public static ValueTask<OrderResult> HandleAsync(CreateOrder request, OrderIds ids, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return new(request.Sku == "blocked" ? new OrderResult(new UnauthorizedError()) : new OrderResult(new OrderCreated(ids.Next())));
        }
    }

    public interface IQuantity
    {
        int Quantity
        {
            get;
        }
    }

    [Middleware]
    public sealed class PositiveQuantity<TRequest, TResponse> where TRequest : struct, IQuantity
    {
        private static readonly ValidationFailed Invalid = new();
        public ValidationFailed? Before(in TRequest command) => command.Quantity < 1 ? Invalid : null;
    }

    public sealed record OrderCreated(int Id);
    public sealed record ValidationFailed;
    public sealed record UnauthorizedError;
    public union OrderResult(OrderCreated, ValidationFailed, UnauthorizedError);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(IOutbox), GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(CreateOrder))]
    [JsonSerializable(typeof(OrderCreated))]
    public partial class OrderJson : JsonSerializerContext;
}
