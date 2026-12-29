using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Zendiator.SourceGenerator;

internal static class GeneratorDiagnostics
{
    internal static DiagnosticDescriptor Rule(string id, string title, DiagnosticSeverity severity = DiagnosticSeverity.Error) =>
        new(id, title, "{0}", "Zendiator", severity, true);
}

internal sealed record Issue(string Id, string Message, string File, TextSpan Span, LinePositionSpan Lines)
{
    internal (string Response, string Case)? MissingCase
    {
        get; init;
    }

    public static Issue At(string id, string message, Location location) =>
        new(id, message, location.GetLineSpan().Path, location.SourceSpan, location.GetLineSpan().Span);

    public void Report(SourceProductionContext context, Compilation? compilation = null)
    {
        var trees = compilation?.SyntaxTrees.Where(t => t.FilePath == File).Take(2).ToArray();
        context.ReportDiagnostic(Diagnostic.Create(GeneratorDiagnostics.Rule(Id, "Zendiator composition",
            Id switch
            {
                "ZEN2100" => DiagnosticSeverity.Info,
                "ZEN2002" or "ZEN2015" => DiagnosticSeverity.Warning,
                _ => DiagnosticSeverity.Error
            }),
            trees?.Length == 1 ? Location.Create(trees[0], Span) : Location.Create(File, Span, Lines),
            properties: MissingCase is { } missing ? ImmutableDictionary<string, string?>.Empty
                .Add("Response", missing.Response).Add("Case", missing.Case) : null, Message));
    }
}

internal sealed record SourceFile(string Name, string Body);
internal readonly record struct Declaration(SourceFile? File, Issue? Error = null, string? Contracts = null);
internal enum Family
{
    Send, SendAsync, Stream, Publish, PublishAsync
}

internal sealed record JsonRoot(string Type, string? Declaration);
internal sealed record Endpoint(string Method, string Pattern, string? EventType, string? Arguments, string? Error,
    string Metadata, bool OnHandler)
{
    internal string Verb => Method == "Sse" ? "Get" : Method;
    internal bool Body => Verb is "Post" or "Patch" or "Put";
}
internal sealed record HttpResponse(string Type, int Status, bool Validation = false);
internal sealed record Message(string Type, string Name, string? Cref, EquatableArray<string> Bases, EquatableArray<Stage> Stages,
    int? Strategy, bool Multi, bool RefLike, EquatableArray<Endpoint> Endpoints, JsonRoot? JsonBase, bool IsPublic, EquatableArray<string> AttributeTypes = default, bool UnionCase = false)
{
    internal bool Matches(string? type)
    {
        if (type == null || type.Length < 2)
            return type == null;
        if (type[1] == ':')
            return type[0] == 'H' ? AttributeTypes.Contains(type.Substring(2)) : Matches(type.Substring(2));
        if (type[0] == '!')
            return !Matches(type.Substring(2, type.Length - 3));
        if (type[0] is not ('&' or '|'))
            return type == Type || Bases.Contains(type);
        var depth = 0;
        for (var i = 2; i < type.Length; ++i)
        {
            if (type[i] == '(')
                ++depth;
            else if (type[i] == ')')
                --depth;
            else if (type[i] == ';' && depth == 0)
            {
                var left = Matches(type.Substring(2, i - 2));
                return left == (type[0] == '|') ? left : Matches(type.Substring(i + 1, type.Length - i - 2));
            }
        }
        return false;
    }
}

internal sealed record Service(string Type, int? Lifetime, EquatableArray<string> Dependencies, bool Static, bool ValueType, bool Constructible, bool ExplicitLifetime,
    EquatableArray<Service> Children = default, bool SingleConstructor = false, bool Disposable = false, bool ThreadSafe = false, bool EmptyConstructor = false, Issue? Site = null)
{
    public bool Shared => Lifetime == null;
    public bool Boxed => ValueType && !Shared;
}

internal sealed record ServiceRegistration(Service Service, bool TryAdd);

internal enum Delivery
{
    Outbox, Notification, Request, SyncRequest, Topic
}
internal sealed record FollowUp(Message Message, string Member, Delivery Delivery);
internal sealed record Cascade(string Envelope, EquatableArray<FollowUp> Messages);

internal sealed record Handler(Message Request, Family Family, string Result, Service Service, string Method, string Cref,
    EquatableArray<string> Arguments, EquatableArray<Stage> Stages, EquatableArray<string> Cases,
    EquatableArray<HttpResponse> Responses, int Order,
    EquatableArray<string> ResultTraits, string? Cursor = null, string? Iterator = null, string? Contract = null, bool ReturnsTask = false,
    string? IteratorFallbackReason = null, bool RequirePooledStream = false, bool ContextFree = false,
    Cascade? Cascade = null, string? ExplicitReceiver = null);

internal sealed record Callback(string Name, bool Static, int Arity, EquatableArray<string> Parameters,
    string Result, bool Awaits, bool Nullable, bool Disposable, bool AsyncDisposable, EquatableArray<string> Constraints, string? Contract,
    EquatableArray<bool> Injectable, EquatableArray<bool> Optional, bool ReturnsTask,
    bool ContextFree = false);

internal sealed record Stage(Service Service, string Cref, EquatableArray<Callback> Methods, string? Predicate,
    EquatableArray<string> Constraints, string? ConfigType = null, string? Config = null);
internal sealed record UnionSelection(string Name, string? Predicate);
internal sealed record Union(string Type, EquatableArray<string> Cases, bool Notification, bool Oblivious,
    bool HasHasValue, EquatableArray<bool> HasTryGetValue, Family? SelectedFamily = null)
{
    internal bool NonBoxing => HasHasValue && HasTryGetValue.All(supported => supported);
}
internal sealed record Options(string Marker, int Cache, bool Plan);
internal sealed record MiddlewareUse(string Type, string? Predicate, Stage? Definition);
internal sealed record ExternalMediator(string Type, EquatableArray<string> Methods, EquatableArray<string> RefLikeRequests, bool CanImport);
internal sealed record Composition(string Namespace, string? Marker, int Cache, bool Plan, bool Telemetry,
    EquatableArray<Handler> Handlers, EquatableArray<Message> Notifications, EquatableArray<Stage> Stages,
    EquatableArray<Union> Unions, bool Scan, string Intercept, bool Extension, Issue Site, EquatableArray<Issue> Issues,
    bool Parallel = false, EquatableArray<ServiceRegistration> Registrations = default, bool GenerateTestProxy = false,
    EquatableArray<ExternalMediator> ExternalMediators = default, bool TestPubSub = false,
    bool Testing = false, EquatableArray<MiddlewareUse> Uses = default, bool AspNet = false, bool PubSub = false,
    EquatableArray<UnionSelection> UnionSelections = default);
internal sealed record Adapter(string Namespace, string? Marker, Issue Site, Message Request, string Method, string Result,
    bool Union, EquatableArray<HttpResponse> Responses);
internal sealed record Output(EquatableArray<SourceFile> Files, EquatableArray<Issue> Issues, EquatableArray<Adapter> Adapters = default, string? Plan = null);
