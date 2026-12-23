using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Zendiator;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class MapPostAttribute(string pattern) : Attribute
{
    public string Pattern { get; } = pattern;
}

public static class ZendiatorHttp
{
    private static JsonTypeInfo<T> Metadata<T>(HttpContext context) =>
        (JsonTypeInfo<T>)context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions.GetTypeInfo(typeof(T));

    public static async ValueTask<T> ReadAsync<T>(HttpContext context)
    {
        if (!context.Request.HasJsonContentType())
            throw new BadHttpRequestException("Expected JSON.", StatusCodes.Status415UnsupportedMediaType);
        try
        {
            return await context.Request.ReadFromJsonAsync(Metadata<T>(context), context.RequestAborted).ConfigureAwait(false)
                ?? throw new BadHttpRequestException("Missing JSON request.");
        }
        catch (System.Text.Json.JsonException error)
        {
            throw new BadHttpRequestException("Invalid JSON request.", error);
        }
    }

    public static Task WriteAsync<T>(HttpContext context, T response, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        if (statusCode is 400 or 403)
            return Results.Problem(statusCode: statusCode, title: statusCode == 400 ? "Validation failed" : "Forbidden").ExecuteAsync(context);
        return context.Response.WriteAsJsonAsync(response, Metadata<T>(context), contentType: null, cancellationToken: context.RequestAborted);
    }
}
