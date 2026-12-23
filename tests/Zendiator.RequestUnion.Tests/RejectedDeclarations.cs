using Microsoft.Extensions.DependencyInjection;
using UnionProbe.Contracts;
using Zendiator;

[ZendiatorComposition("rejectedRequestUnion")]
public sealed class RejectedApp
{
    public static void Register(IServiceCollection services) => services.AddZendiator<RejectedApp>(static configuration =>
    {
        configuration.AddHandler<ReferenceHandler>();
#if REJECT_CONFLICT
        configuration.AddHandler<StructHandler>();
        configuration.AddHandler<ManualHandler>();
        configuration.RequestUnion<ManualRequest>();
#elif REJECT_MISSING
        configuration.RequestUnion<MissingCases>();
#elif REJECT_EXTENSION_ROUTE || REJECT_GENERIC_EXTENSION_ROUTE
        configuration.AddHandler<StructHandler>();
        configuration.RequestUnion<MissingCases>();
#elif REJECT_RESULT
        configuration.AddHandler<DifferentResultHandler>();
        configuration.RequestUnion<Incompatible>();
#elif REJECT_REQUEST_NULLABILITY
        configuration.AddHandler<NonnullableBoxHandler>();
        configuration.AddHandler<EquivalentCasesHandler>();
        configuration.RequestUnion<NullableCase>();
#elif REJECT_OVERLAP
        configuration.AddHandler<BaseRequestHandler>();
        configuration.AddHandler<DerivedRequestHandler>();
        configuration.RequestUnion<OverlappingCases>();
#elif REJECT_DUPLICATE
        configuration.AddHandler<StructHandler>();
        configuration.RequestUnion<MetadataRequest>();
        configuration.RequestUnion<MetadataRequest>();
#elif REJECT_DUPLICATE_CONFIGURATION
        configuration.AddHandler<StructHandler>();
        configuration.RequestUnion<MetadataRequest>();
#elif REJECT_NOT_UNION
        configuration.RequestUnion<int>();
#elif REJECT_SYNC_ONLY
        configuration.AddHandler<SyncOnlyHandler>();
        configuration.RequestUnion<SyncOnlyCase>();
#elif REJECT_STREAM_ONLY
        configuration.AddHandler<StreamOnlyHandler>();
        configuration.RequestUnion<StreamOnlyCase>();
#elif REJECT_CASE_TYPE
        configuration.RequestUnion<InvalidCaseType>();
#elif REJECT_SOURCE_VALUE
        configuration.AddHandler<StructHandler>();
        configuration.RequestUnion<CustomValue>();
#elif REJECT_METADATA_CONSTRUCTOR
        configuration.AddHandler<StructHandler>();
        configuration.AddHandler<MetadataHandler>();
        configuration.RequestUnion<MalformedMetadata>();
#elif REJECT_METADATA_VALUE
        configuration.AddHandler<StructHandler>();
        configuration.RequestUnion<MutableValue>();
#elif REJECT_METADATA_MARKER
        configuration.AddHandler<StructHandler>();
        configuration.RequestUnion<MissingUnionInterface>();
        configuration.RequestUnion<ForeignUnionMarker>();
#endif
    });

#if REJECT_DUPLICATE_CONFIGURATION
    public static void RegisterAgain(IServiceCollection services) => services.AddZendiator<RejectedApp>(static configuration =>
    {
        configuration.UseMiddleware<ReferenceHook>();
        configuration.AddHandler<ReferenceHandler>();
        configuration.AddHandler<StructHandler>();
        configuration.RequestUnion<MetadataRequest>();
    });
#endif
}

public union MissingCases(ReferenceRequest, MissingReference, StructRequest);
public union Incompatible(ReferenceRequest, DifferentResult);
public union OverlappingCases(BaseRequest, DerivedRequest);
public union SyncOnlyCase(ReferenceRequest, SyncOnlyRequest);
public union StreamOnlyCase(ReferenceRequest, StreamOnlyRequest);
public union InvalidCaseType(ReferenceRequest, InvalidCase);

#if REJECT_REQUEST_NULLABILITY
public union NullableCase(Box<string?>, ZeroStructRequest);

[Handler]
public sealed class NonnullableBoxHandler : IRequestHandler<Box<string>, string>
{
    public ValueTask<string> HandleAsync(Box<string> request, CancellationToken token) => new(request.Value);
}
#endif

#if REJECT_SOURCE_VALUE
public partial union CustomValue(ReferenceRequest, StructRequest);

public partial union CustomValue
{
    public object? Value => new StructRequest("custom");
}
#endif

public record BaseRequest : IRequest<Outcome>;
public sealed record DerivedRequest : BaseRequest;
public sealed record MissingReference : IRequest<Outcome>;
public sealed record DifferentResult : IRequest<int>;
public sealed record SyncOnlyRequest : ISyncRequest<Outcome>;
public sealed record StreamOnlyRequest : IStreamRequest<int>;
public interface InvalidCase;

#if REJECT_EXTENSION_ROUTE || REJECT_GENERIC_EXTENSION_ROUTE
public static class MissingRouteExtensions
{
#if REJECT_EXTENSION_ROUTE
    extension(global::Generated.RejectedApp.IZendiator mediator)
#else
    extension<T>(T mediator)
#endif
    {
        public ValueTask<Outcome> SendAsync(MissingReference request, CancellationToken token) =>
            throw new InvalidOperationException("The missing case used an extension method.");
    }
}
#endif

[Handler]
public sealed class BaseRequestHandler : IRequestHandler<BaseRequest, Outcome>
{
    public ValueTask<Outcome> HandleAsync(BaseRequest request, CancellationToken token) => new(new Outcome(new Success("base")));
}

[Handler]
public sealed class DerivedRequestHandler : IRequestHandler<DerivedRequest, Outcome>
{
    public ValueTask<Outcome> HandleAsync(DerivedRequest request, CancellationToken token) => new(new Outcome(new Success("derived")));
}

[Handler]
public sealed class DifferentResultHandler : IRequestHandler<DifferentResult, int>
{
    public ValueTask<int> HandleAsync(DifferentResult request, CancellationToken token) => new(42);
}

[Handler]
public sealed class MetadataHandler : IRequestHandler<MetadataBase, int>, IRequestHandler<MetadataDerived, int>
{
    public ValueTask<int> HandleAsync(MetadataBase request, CancellationToken token) => new(1);
    public ValueTask<int> HandleAsync(MetadataDerived request, CancellationToken token) => new(2);
}

[Handler]
public sealed class SyncOnlyHandler : ISyncRequestHandler<SyncOnlyRequest, Outcome>
{
    public Outcome Handle(SyncOnlyRequest request, CancellationToken token) => new Success("sync");
}

[Handler]
public sealed class StreamOnlyHandler : IStreamSourceHandler<StreamOnlyRequest, int, StreamOnlyHandler.Cursor>
{
    public ValueTask<Cursor> OpenAsync(StreamOnlyRequest request, CancellationToken token) => new(new Cursor());

    public sealed class Cursor : IAsyncEnumerator<int>
    {
        public int Current => 0;
        public ValueTask<bool> MoveNextAsync() => new(false);
        public ValueTask DisposeAsync() => default;
    }
}
