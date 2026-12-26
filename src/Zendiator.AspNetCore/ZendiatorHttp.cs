using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Zendiator.Streaming;

namespace Zendiator;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class MapPostAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class MapGetAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class MapPutAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class MapDeleteAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class MapPatchAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class MapSseAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
    public string? EventType
    {
        get; set;
    }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class HttpStatusAttribute(int statusCode) : Attribute
{
    public int StatusCode { get; } = statusCode;
}

public static class ZendiatorHttp
{
    public static JsonTypeInfo<T> ResolveMetadata<T>(IServiceProvider services) =>
        (JsonTypeInfo<T>)services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()
            .Value.SerializerOptions.GetTypeInfo(typeof(T));

    public static ValueTask<T> ReadAsync<T>(HttpContext context) => ReadAsync<T>(context, null);

    public static async ValueTask<T> ReadAsync<T>(HttpContext context, JsonTypeInfo<T>? metadata)
    {
        if (!context.Request.HasJsonContentType())
            throw new BadHttpRequestException("Expected JSON.", StatusCodes.Status415UnsupportedMediaType);
        try
        {
            return await context.Request.ReadFromJsonAsync(metadata ?? ResolveMetadata<T>(context.RequestServices), context.RequestAborted).ConfigureAwait(false)
                ?? throw new BadHttpRequestException("Missing JSON request.");
        }
        catch (JsonException error)
        {
            throw new BadHttpRequestException("Invalid JSON request.", error);
        }
    }

    public static Task WriteAsync<T>(HttpContext context, T response, int statusCode) => WriteAsync(context, response, statusCode, null);

    public static Task WriteAsync<T>(HttpContext context, T response, int statusCode, JsonTypeInfo<T>? metadata)
    {
        if (response is IValidationErrors validation)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            var details = new HttpValidationProblemDetails(new Dictionary<string, string[]>(validation.Errors))
            {
                Status = StatusCodes.Status400BadRequest
            };
            return context.Response.WriteAsJsonAsync(details, ProblemJson.Default.HttpValidationProblemDetails,
                "application/problem+json", context.RequestAborted);
        }
        context.Response.StatusCode = statusCode;
        if (statusCode == StatusCodes.Status204NoContent)
            return Task.CompletedTask;
        if (statusCode >= 400)
        {
            var problem = new ProblemDetails { Status = statusCode, Title = statusCode == 400 ? "Validation failed" : ReasonPhrases.GetReasonPhrase(statusCode) };
            return context.Response.WriteAsJsonAsync(problem, ProblemJson.Default.ProblemDetails,
                "application/problem+json", context.RequestAborted);
        }
        return context.Response.WriteAsJsonAsync(response, metadata ?? ResolveMetadata<T>(context.RequestServices),
            contentType: null, cancellationToken: context.RequestAborted);
    }

    public static T BindParameter<T>(HttpContext context, string name) where T : IParsable<T> =>
        BindParameter<T>(context, name, static value => T.Parse(value, CultureInfo.InvariantCulture));

    public static T BindParameter<T>(HttpContext context, string name, Func<string, T> parse, bool optional = false, T fallback = default!)
    {
        var request = context.Request;
        string? value = null;
        if (request.RouteValues.TryGetValue(name, out var route) && route != null)
            value = Convert.ToString(route, CultureInfo.InvariantCulture);
        else if (request.Query.TryGetValue(name, out var values))
        {
            if (values.Count != 1)
                throw new BadHttpRequestException($"Expected one value for '{name}'.");
            value = values[0];
        }
        if (value == null)
            return optional ? fallback : throw new BadHttpRequestException($"Missing parameter '{name}'.");
        try
        {
            return parse(value);
        }
        catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
        {
            throw new BadHttpRequestException($"Invalid parameter '{name}'.", error);
        }
    }

    public static Task WriteSseAsync<TRequest, TItem>(HttpContext context, PooledStream<TRequest, TItem> stream,
        JsonTypeInfo<TItem>? metadata = null, string? eventType = null) =>
        WriteEventsAsync(context, stream.GetAsyncEnumerator(context.RequestAborted), metadata, eventType);

    public static Task WriteSseAsync<TItem>(HttpContext context, IAsyncEnumerable<TItem> stream,
        JsonTypeInfo<TItem>? metadata = null, string? eventType = null) =>
        WriteEventsAsync(context, stream.GetAsyncEnumerator(context.RequestAborted), metadata, eventType);

    private static async Task WriteEventsAsync<TItem, TEnumerator>(HttpContext context, TEnumerator items,
        JsonTypeInfo<TItem>? metadata, string? eventType) where TEnumerator : IAsyncEnumerator<TItem>
    {
        try
        {
            if (eventType?.AsSpan().ContainsAny('\r', '\n', '\0') == true)
                throw new ArgumentException("Invalid SSE event type.", nameof(eventType));
            metadata ??= ResolveMetadata<TItem>(context.RequestServices);
            var prefix = eventType == null ? null : Encoding.UTF8.GetBytes($"event: {eventType}\n");
            var cancellation = context.RequestAborted;
            var response = context.Response;
            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-cache";
            await response.StartAsync(cancellation).ConfigureAwait(false);
            var body = response.BodyWriter;
            using var writer = new Utf8JsonWriter(body);
            while (await items.MoveNextAsync().ConfigureAwait(false))
            {
                cancellation.ThrowIfCancellationRequested();
                if (prefix != null)
                    body.Write(prefix);
                body.Write("data: "u8);
                writer.Reset(body);
                JsonSerializer.Serialize(writer, items.Current, metadata);
                writer.Flush();
                body.Write("\n\n"u8);
                var result = await body.FlushAsync(cancellation).ConfigureAwait(false);
                if (result.IsCanceled || result.IsCompleted)
                    break;
            }
        }
        finally
        {
            await items.DisposeAsync().ConfigureAwait(false);
        }
    }
}

[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
internal partial class ProblemJson : JsonSerializerContext;
