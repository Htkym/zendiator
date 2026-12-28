#if NET11_0_OR_GREATER && !CONTROL_ONLY
extern alias framework;
#endif
global using @nint = System.String;
global using @nuint = System.Decimal;

using Microsoft.Extensions.DependencyInjection;
using UnionProbe.Contracts;
using Zendiator;
using IZendiator = global::Generated.App.IZendiator;

var state = new ProbeState();
var services = new ServiceCollection();
services.AddSingleton(state);
services.AddZendiator<App>(static configuration =>
{
    configuration.AddHandler<ManualHandler>();
    configuration.AddHandler<ReferenceHandler>();
    configuration.AddHandler<StructHandler>();
    configuration.UseMiddleware<ReferenceHook>();
    configuration.UseMiddleware<StructHook>();
#if !CONTROL_ONLY
    configuration.AddHandler<EquivalentCasesHandler>();
    configuration.AddHandler<IdentityResultHandler>();
    configuration.AddHandler<DynamicResultHandler<dynamic>>();
    configuration.AddHandler<NativeHandler<IntPtr>>();
    configuration.AddHandler<NativeHandler<UIntPtr>>();
    configuration.RequestUnion<SourceRequest<StructRequest>>();
    configuration.RequestUnion<MetadataRequest>();
#nullable disable annotations
    configuration.RequestUnion<ObliviousChoice<string>>();
#nullable enable annotations
    configuration.RequestUnion<EquivalentCases>();
    configuration.RequestUnion<SpoofedValue>();
    configuration.RequestUnion<GeneratedRequest>();
    configuration.RequestUnion<TupleResultRequest>();
    configuration.RequestUnion<DynamicResultRequest>();
    configuration.RequestUnion<AllDynamicResultRequest>();
    configuration.RequestUnion<NativeChoice<IntPtr>>();
    configuration.RequestUnion<NativeChoice<UIntPtr>>();
#endif
});
#if !CONTROL_ONLY
services.AddZendiator(static configuration =>
{
    configuration.AddHandler<Numbers>();
    configuration.AddHandler<NumberStream>();
    configuration.AddHandler<NoticeObserver>();
    configuration.RequestUnion<NumberRequest>();
#if NET11_0_OR_GREATER
    configuration.RequestUnion<InlineNumbers>();
#endif
    configuration.NotificationUnion<Notice>();
});
#endif
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();
#if !CONTROL_ONLY
var concrete = (global::Generated.App.Mediator)mediator;
var other = scope.ServiceProvider.GetRequiredService<global::Zendiator.IZendiator>();
foreach (var (number, expected) in new (NumberRequest, int)[] { (new DoubleNumber(21), 42), (new TripleNumber(15), 45) })
{
    Check(other.Send(number) == expected && await other.SendAsync(number) == expected, "default sync and async union");
    var items = new List<int>();
    await foreach (var item in other.StreamAsync(number))
        items.Add(item);
    Check(items.SequenceEqual([expected, expected + 1]), "default stream union");
}
var notices = new List<string>();
Notice notice = new Created(notices);
other.Publish(in notice);
notice = new Archived(notices);
await other.PublishAsync(notice);
Check(notices.SequenceEqual(["created", "archived"]), "default sync and async notification union");
var created = new Created(notices);
other.Publish<Created>(in created);
Check(notices.SequenceEqual(["created", "archived", "created"]), "generic synchronous value notification");
#endif
var routes = new (string Name, Func<bool, string, CancellationToken, ValueTask<Outcome>> Send)[]
{
    ("typed", (reference, name, token) => reference
        ? mediator.SendAsync(new ReferenceRequest(name), token) : mediator.SendAsync(new StructRequest(name), token)),
    ("manual", (reference, name, token) => mediator.SendAsync(reference
        ? new ManualRequest(new ReferenceRequest(name)) : new ManualRequest(new StructRequest(name)), token)),
#if !CONTROL_ONLY
    ("source", (reference, name, token) => mediator.SendAsync(reference
        ? new SourceRequest<StructRequest>(new ReferenceRequest(name)) : new SourceRequest<StructRequest>(new StructRequest(name)), token)),
    ("metadata", (reference, name, token) =>
    {
        MetadataRequest request = reference ? new ReferenceRequest(name) : new StructRequest(name);
        return concrete.SendAsync(request, token);
    }),
    ("oblivious interface", (reference, name, token) =>
    {
        ObliviousChoice<string?> request = reference ? new ReferenceRequest(name) : new StructRequest(name);
        return mediator.SendAsync(request, token);
    }),
    ("oblivious concrete", (reference, name, token) =>
    {
        ObliviousChoice<string> request = reference ? new ReferenceRequest(name) : new StructRequest(name);
        return concrete.SendAsync(request, token);
    }),
#endif
};
foreach (var (route, send) in routes)
{
    using var cancellation = new CancellationTokenSource();
    var token = cancellation.Token;
    var success = Start(true, " Ada ");
    state.Gate.SetResult();
    Check(await success is Success { Name: "Ada" }, route + " success");
    CheckPipeline("reference");

    var failure = Start(false, " ");
    state.Gate.SetResult();
    Check(await failure is Failure { Field: "Name" }, route + " failure");
    CheckPipeline("struct");

    var sentinel = new FormatException(route);
    var fault = Start(true, "Ada");
    state.Gate.SetException(sentinel);
    try
    {
        await fault;
        throw new InvalidOperationException(route + " accepted a fault");
    }
    catch (FormatException error) when (ReferenceEquals(error, sentinel)) { }
    CheckPipeline("reference");

    var canceled = Start(false, "Ada");
    cancellation.Cancel();
    try
    {
        await canceled;
        throw new InvalidOperationException(route + " accepted cancellation");
    }
    catch (OperationCanceledException error) when (error.CancellationToken == token) { }
    CheckPipeline("struct");

    ValueTask<Outcome> Start(bool reference, string name)
    {
        state.Reset();
        var pending = send(reference, name, token);
        Check(!pending.IsCompleted, route + " must remain pending");
        CheckPipeline(reference ? "reference" : "struct");
        return pending;
    }

    void CheckPipeline(string kind) =>
        Check(state.Token == token && state.Calls.SequenceEqual([kind + " hook", kind + " handler"]),
            route + " " + kind + " pipeline");
}

#if !CONTROL_ONLY
var delegatingConstructors = new (string Kind, string Name, Func<ValueTask<Outcome>> Send)[]
{
    ("reference", "Ada Lovelace", () => mediator.SendAsync(new SourceRequest<StructRequest>(" Ada", "Lovelace "))),
    ("reference", "source", () => mediator.SendAsync(new SourceRequest<StructRequest>())),
    ("reference", "Ada", () => mediator.SendAsync(new SourceRequest<StructRequest>(" Ada "))),
    ("struct", "first", () => mediator.SendAsync(SourceRequest<StructRequest>.FromFirst([new StructRequest(" first ")]))),
    ("struct", "Import 2", () => concrete.SendAsync(new MetadataRequest(" Import ", 2))),
    ("struct", "metadata", () => concrete.SendAsync(new MetadataRequest())),
    ("reference", "unmarked", () => concrete.SendAsync(new MetadataRequest(" unmarked ", true))),
    ("reference", "Grace", () => concrete.SendAsync(new MetadataRequest(" Grace "))),
    ("reference", "Metadata 3", () => concrete.SendAsync(MetadataRequest.FromNumber(3)))
};
foreach (var (kind, name, send) in delegatingConstructors)
{
    state.Reset();
    var pending = send();
    state.Gate.SetResult();
    Check(await pending is Success success && success.Name == name, $"delegating constructor result for {name}");
    Check(state.Calls.SequenceEqual([kind + " hook", kind + " handler"]), $"delegating constructor pipeline for {name}");
}

EquivalentCases equivalent = new Box<object>("dynamic");
Check(await mediator.SendAsync(equivalent) == "dynamic", "dynamic case");
equivalent = new Box<(int, string)>((42, "tuple"));
Check(await mediator.SendAsync(equivalent) == "42 tuple", "named tuple case");
equivalent = new ObliviousRequest("oblivious");
Check(await mediator.SendAsync(equivalent) == "oblivious", "oblivious case");

var namedTuple = await mediator.SendAsync(new TupleResultRequest(new NamedTupleRequest()));
var unnamedTuple = await concrete.SendAsync(new TupleResultRequest(new UnnamedTupleRequest()));
var renamedTuple = await mediator.SendAsync(new TupleResultRequest(new RenamedTupleRequest()));
Check((namedTuple.Item1, namedTuple.Count) == ("named", 1), "named tuple result");
Check((unnamedTuple.Item1, unnamedTuple.Count) == ("unnamed", 2), "unnamed tuple result");
Check((renamedTuple.Item1, renamedTuple.Count) == ("renamed", 3), "renamed tuple result");

var signed = new NativeCase<IntPtr>(new IntPtr(11));
var signedOther = new NativeOther<IntPtr>(new IntPtr(-21));
var unsigned = new NativeCase<UIntPtr>(new UIntPtr(12));
var unsignedOther = new NativeOther<UIntPtr>(new UIntPtr(22));
Check(await mediator.SendAsync(signed) == (new IntPtr(11), 1), "direct signed case");
Check(await concrete.SendAsync(unsigned) == (new UIntPtr(12), 1), "direct unsigned case");
var signedFirst = await mediator.SendAsync(new NativeChoice<IntPtr>(signed));
var signedSecond = await concrete.SendAsync(new NativeChoice<IntPtr>(signedOther));
var unsignedFirst = await concrete.SendAsync(new NativeChoice<UIntPtr>(unsigned));
var unsignedSecond = await mediator.SendAsync(new NativeChoice<UIntPtr>(unsignedOther));
Check(signedFirst.Item1 == new IntPtr(11) && signedFirst.Count == 1, "signed reference interceptor");
Check(signedSecond.Item1 == new IntPtr(-21) && signedSecond.Count == 2, "signed second interceptor");
Check(unsignedFirst.Item1 == new UIntPtr(12) && unsignedFirst.Count == 1, "unsigned reference interceptor");
Check(unsignedSecond.Item1 == new UIntPtr(22) && unsignedSecond.Count == 2, "unsigned second interceptor");

ValueTask<object> SendObject(DynamicResultRequest request) => mediator.SendAsync(request);
var dynamicRequest = DynamicRequests.First("dynamic");
var objectRequest = new ObjectRequest();
var directDynamic = mediator.SendAsync(dynamicRequest);
ValueTask<object> directObject = mediator.SendAsync(objectRequest);
Check(await directDynamic is "dynamic" && await SendObject(dynamicRequest) is "dynamic", "dynamic result");
Check(await directObject is "object" && await SendObject(objectRequest) is "object", "object result");
var firstDynamicReply = await mediator.SendAsync(new AllDynamicResultRequest(dynamicRequest));
var secondDynamicReply = await concrete.SendAsync(new AllDynamicResultRequest(DynamicRequests.Second("second")));
#if VERIFY_DYNAMIC_MEMBER_ACCESS
Check((int)(await DynamicRequests.Manual(new AllDynamicResultRequest(dynamicRequest))).Length == 7, "hand-written dynamic result");
Check((int)firstDynamicReply.Length == 7, "dynamic interface result");
Check((int)secondDynamicReply.Length == 6, "dynamic implementation result");
#else
Check(firstDynamicReply is "dynamic" && secondDynamicReply is "second", "dynamic result values");
#endif

state.Reset();
foreach (var sendEmpty in new Func<ValueTask<Outcome>>[]
{
    () => mediator.SendAsync(default(SourceRequest<StructRequest>)),
    () => concrete.SendAsync(default(MetadataRequest)),
    () => mediator.SendAsync(default(SpoofedValue))
})
{
    try
    {
        _ = sendEmpty();
        throw new InvalidOperationException("An empty union was dispatched.");
    }
    catch (ArgumentException error) when (error.ParamName == "request") { }
}
Check(state.Calls.Count == 0, "empty union called a case pipeline");
Check(SpoofedValue.ValueReads == 0, "empty metadata union called the Value getter");

var referenceGenerated = new GeneratedRequest(new Box<object>("reference"));
var structGenerated = new GeneratedRequest(default(ZeroStructRequest));
SendGenerated();
var bytesBefore = GC.GetAllocatedBytesForCurrentThread();
SendGenerated();
var bytesAllocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
Check(bytesAllocated == 0, $"GeneratedRequest dispatch allocated {bytesAllocated} bytes.");
Console.WriteLine("GeneratedRequest 0 B/op");

#if NET11_0_OR_GREATER
var inlineNumber = new InlineNumbers(new DoubleNumber(21));
Check(other.SendAsync(new InlineNumbers(new TripleNumber(15))).Result == 45, "inline reference case");
SendInline();
bytesBefore = GC.GetAllocatedBytesForCurrentThread();
SendInline();
bytesAllocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
Check(bytesAllocated == 0, $"InlineNumbers dispatch allocated {bytesAllocated} bytes.");
Console.WriteLine("InlineNumbers 0 B/op");

void SendInline()
{
    for (var i = 0; i < 10_000; i++)
        Check(other.Send(in inlineNumber) == 42 && other.SendAsync(inlineNumber).Result == 42, "inline value case");
}
#endif

void SendGenerated()
{
    for (var i = 0; i < 10_000; i++)
    {
        Check(mediator.SendAsync(referenceGenerated).Result == "reference", "generated reference case");
        Check(mediator.SendAsync(structGenerated).Result == "zero", "generated zero-value struct case");
    }
}
#endif

#if REJECT_CONFLICT || REJECT_METADATA_CONSTRUCTOR || REJECT_METADATA_VALUE || REJECT_METADATA_MARKER
var rejectedServices = new ServiceCollection();
try
{
    RejectedApp.Register(rejectedServices);
    throw new InvalidOperationException("The invalid union registration was intercepted.");
}
catch (InvalidOperationException error) when (error.Message.StartsWith("Call AddZendiator directly with Zendiator source generation enabled.", StringComparison.Ordinal)) { }
Check(rejectedServices.Count == 0, "invalid union registered services");
Console.WriteLine("REJECTED UNION REGISTRATION ALL-OK");
#endif

Console.WriteLine("REQUEST-UNIONS ALL-OK");

static void Check(bool condition, string scenario)
{
    if (!condition)
        throw new InvalidOperationException(scenario);
}

[ZendiatorComposition("requestUnions")]
public sealed class App;

public union SourceRequest<T>(ReferenceRequest, T)
{
    public SourceRequest(string first, string last) : this(new ReferenceRequest($"{first} {last}")) { }
    public SourceRequest() : this(" source ") { }
    internal SourceRequest(string name) : this(new ReferenceRequest(name)) { }
    private SourceRequest(T[] requests) : this(requests[0]) { }

    public static SourceRequest<T> FromFirst(T[] requests) => new(requests);
}

public union ManualRequest(ReferenceRequest, StructRequest) : IRequest<Outcome>;

#if !CONTROL_ONLY
public readonly record struct DoubleNumber(int Value) : IRequest<int>, ISyncRequest<int>, IStreamRequest<int>;
public sealed record TripleNumber(int Value) : IRequest<int>, ISyncRequest<int>, IStreamRequest<int>;
public union NumberRequest(DoubleNumber, TripleNumber);

#if NET11_0_OR_GREATER
[framework::System.Runtime.CompilerServices.Union]
public readonly struct InlineNumbers : framework::System.Runtime.CompilerServices.IUnion
{
    private readonly DoubleNumber? _number;
    private readonly TripleNumber? _other;
    public InlineNumbers(DoubleNumber number) => _number = number;
    public InlineNumbers(TripleNumber other) => _other = other;
    public bool HasValue => _number.HasValue || _other != null;
    public object? Value => _number.HasValue ? (object)_number.Value : _other;
    public bool TryGetValue(out DoubleNumber value)
    {
        value = _number.GetValueOrDefault();
        return _number.HasValue;
    }
    public bool TryGetValue(out TripleNumber value)
    {
        value = _other!;
        return _other != null;
    }
}
#endif

[Handler]
public sealed class Numbers : IRequestHandler<DoubleNumber, int>, ISyncRequestHandler<DoubleNumber, int>,
    IRequestHandler<TripleNumber, int>, ISyncRequestHandler<TripleNumber, int>
{
    public int Handle(DoubleNumber request, CancellationToken token) => request.Value * 2;
    public int Handle(TripleNumber request, CancellationToken token) => request.Value * 3;
    public ValueTask<int> HandleAsync(DoubleNumber request, CancellationToken token) => new(Handle(request, token));
    public ValueTask<int> HandleAsync(TripleNumber request, CancellationToken token) => new(Handle(request, token));
}

[Handler]
public sealed class NumberStream : IStreamHandler<DoubleNumber, int>, IStreamHandler<TripleNumber, int>
{
    public IAsyncEnumerable<int> Handle(DoubleNumber request, CancellationToken token) => Read(request.Value * 2, token);
    public IAsyncEnumerable<int> Handle(TripleNumber request, CancellationToken token) => Read(request.Value * 3, token);

    private static async IAsyncEnumerable<int> Read(int value, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        yield return value;
        await Task.Yield();
        yield return value + 1;
    }
}

public readonly record struct Created(List<string> Trace) : INotification;
public sealed record Archived(List<string> Trace) : INotification;
public union Notice(Created, Archived);

[Handler]
public sealed class NoticeObserver : ISyncNotificationHandler<Created>, ISyncNotificationHandler<Archived>
{
    public void Handle(in Created notification, CancellationToken token) => notification.Trace.Add("created");
    public void Handle(in Archived notification, CancellationToken token) => notification.Trace.Add("archived");
}

public union GeneratedRequest(Box<object>, ZeroStructRequest);
public readonly struct ZeroStructRequest : IRequest<string>;

public union TupleResultRequest(NamedTupleRequest, UnnamedTupleRequest, RenamedTupleRequest);
public sealed class NamedTupleRequest : IRequest<(string Name, int Count)>;
public readonly struct UnnamedTupleRequest : IRequest<(string, int Count)>;
public sealed class RenamedTupleRequest : IRequest<(string Title, int Count)>;

public union NativeChoice<T>(NativeCase<T>, NativeOther<T>) where T : unmanaged;
public sealed record NativeCase<T>(T Number) : IRequest<(T Value, int Count)> where T : unmanaged;
public sealed record NativeOther<T>(T Number) : IRequest<(T Other, int Count)> where T : unmanaged;

[Handler]
public sealed class NativeHandler<T> : IRequestHandler<NativeCase<T>, (T Value, int Count)>,
    IRequestHandler<NativeOther<T>, (T Other, int Count)> where T : unmanaged
{
    public ValueTask<(T Value, int Count)> HandleAsync(NativeCase<T> request, CancellationToken token) => new((request.Number, 1));
    public ValueTask<(T Other, int Count)> HandleAsync(NativeOther<T> request, CancellationToken token) => new((request.Number, 2));
}

public static class RequestUnionExtensions
{
    extension(IZendiator mediator)
    {
        public ValueTask<Outcome> SendAsync(SourceRequest<StructRequest> request, CancellationToken token) =>
            throw new InvalidOperationException("The source union used an extension method.");

        public ValueTask<Outcome> SendAsync(ReferenceRequest request, CancellationToken token) =>
            throw new InvalidOperationException("The reference case used an extension method.");
    }

    public static ValueTask<Outcome> SendAsync(this IZendiator mediator, MetadataRequest request, CancellationToken token) =>
        throw new InvalidOperationException("The metadata union used an extension method.");

    public static bool ContainsAnyExcept(this ReadOnlySpan<byte> span, byte value) =>
        throw new InvalidOperationException("The union used a consumer extension method.");
}

[Handler]
public sealed class IdentityResultHandler : IRequestHandler<NamedTupleRequest, (string Name, int Count)>,
    IRequestHandler<UnnamedTupleRequest, (string, int Count)>, IRequestHandler<RenamedTupleRequest, (string Title, int Count)>,
    IRequestHandler<ObjectRequest, object>
{
    public ValueTask<(string Name, int Count)> HandleAsync(NamedTupleRequest request, CancellationToken token) => new(("named", 1));
    public ValueTask<(string, int Count)> HandleAsync(UnnamedTupleRequest request, CancellationToken token) => new(("unnamed", 2));
    public ValueTask<(string Title, int Count)> HandleAsync(RenamedTupleRequest request, CancellationToken token) => new(("renamed", 3));
    public ValueTask<object> HandleAsync(ObjectRequest request, CancellationToken token) => new("object");
}

[Handler]
public sealed class DynamicResultHandler<T> : IRequestHandler<DynamicRequest<T>, T>, IRequestHandler<SecondDynamicRequest<T>, T> where T : class
{
    public ValueTask<T> HandleAsync(DynamicRequest<T> request, CancellationToken token) => new(request.Value);
    public ValueTask<T> HandleAsync(SecondDynamicRequest<T> request, CancellationToken token) => new(request.Value);
}

[Handler]
public sealed class EquivalentCasesHandler : IRequestHandler<Box<object>, string>, IRequestHandler<Box<(int, string)>, string>,
    IRequestHandler<ObliviousRequest, string>, IRequestHandler<ZeroStructRequest, string>
{
    public ValueTask<string> HandleAsync(Box<object> request, CancellationToken token) => new((string)request.Value);
    public ValueTask<string> HandleAsync(Box<(int, string)> request, CancellationToken token) => new($"{request.Value.Item1} {request.Value.Item2}");
    public ValueTask<string> HandleAsync(ObliviousRequest request, CancellationToken token) => new(request.Value);
    public ValueTask<string> HandleAsync(ZeroStructRequest request, CancellationToken token) => new("zero");
}
#endif

[Handler]
public sealed class ManualHandler(IZendiator mediator) : IRequestHandler<ManualRequest, Outcome>
{
    public ValueTask<Outcome> HandleAsync(ManualRequest request, CancellationToken token) => request.Value switch
    {
        ReferenceRequest reference => mediator.SendAsync(reference, token),
        StructRequest value => mediator.SendAsync(value, token),
        _ => throw new ArgumentException("Expected a request case.", nameof(request))
    };
}

[Handler]
public sealed class ReferenceHandler(ProbeState state) : IRequestHandler<ReferenceRequest, Outcome>
{
    public ValueTask<Outcome> HandleAsync(ReferenceRequest request, CancellationToken token) => state.Handle("reference", request.Name, token);
}

[Handler]
public sealed class StructHandler(ProbeState state) : IRequestHandler<StructRequest, Outcome>
{
    public ValueTask<Outcome> HandleAsync(StructRequest request, CancellationToken token) => state.Handle("struct", request.Name, token);
}

[Middleware]
public sealed class ReferenceHook(ProbeState state)
{
    public ReferenceRequest Before(ReferenceRequest request, CancellationToken token)
    {
        state.Calls.Add("reference hook");
        return request with { Name = request.Name.Trim() };
    }
}

[Middleware]
public sealed class StructHook(ProbeState state)
{
    public StructRequest Before(StructRequest request, CancellationToken token)
    {
        state.Calls.Add("struct hook");
        return request with { Name = request.Name.Trim() };
    }
}

public sealed class ProbeState
{
    public List<string> Calls { get; } = [];
    public TaskCompletionSource Gate { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public CancellationToken Token { get; private set; }

    public void Reset()
    {
        Calls.Clear();
        Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Token = default;
    }

    public async ValueTask<Outcome> Handle(string kind, string name, CancellationToken token)
    {
        Calls.Add(kind + " handler");
        Token = token;
        await Gate.Task.WaitAsync(token);
        return name.Length == 0 ? new Failure("Name") : new Success(name);
    }
}
