using Microsoft.CodeAnalysis;
using Xunit;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Theory]
    [InlineData(16, false)]
    [InlineData(17, true)]
    public void Object_dispatch_uses_exact_type_lookup_above_sixteen_routes(int count, bool frozen)
    {
        var routes = string.Concat(Enumerable.Range(0, count).Select(i =>
            TypedRoute.Replace("Message", $"Message{i}").Replace("Receiver", $"Handler{i}")));
        var files = Sources(Compile(SyncCompilation(Imports + routes + Configure(), "ObjectDispatch")));
        var dispatch = Assert.Single(files, text => text.Contains("public bool TrySendAsync("));
        Assert.Equal(frozen, dispatch.Contains("FrozenDictionary"));
        Assert.Equal(!frozen, dispatch.Contains("switch (request)"));
    }

    [Theory]
    [InlineData("int", "Message, Other", true)]
    [InlineData("string", "Message, Other", false)]
    [InlineData("int", "Message, Other?", false)]
    [InlineData("int", "Message, DateTime", false)]
    public void Request_union_requires_compatible_registered_cases(string result, string cases, bool valid)
    {
        var code = Imports + TypedRoute + $$"""
            public sealed record Other : IRequest<{{result}}>;
            [Handler]
            public sealed class Handler2 : IRequestHandler<Other, {{result}}>
            {
                public ValueTask<{{result}}> HandleAsync(Other message, CancellationToken token) => default;
            }
            public union Choice({{cases}});
            """ + Configure("c.RequestUnion<Choice>();");
        var input = SyncCompilation(code, "Union");
        if (valid)
            Compile(input);
        else
            Assert.Contains(SyncDriver().RunGenerators(input, TestContext.Current.CancellationToken).GetRunResult().Diagnostics, d => d.Id == "ZEN2000");
    }

    [Theory]
    [InlineData("Error?", true)]
    [InlineData("UnionOutcome<Error>", true)]
    [InlineData("Other?", false)]
    [InlineData("UnionOutcome<Other>", false)]
    public void Only_a_declared_response_case_can_short_circuit(string value, bool valid)
    {
        var code = Imports + $$"""
            public readonly record struct Error(int Code);
            public readonly record struct Other(int Code);
            public union Reply(int, Error);
            public sealed record Command : IRequest<Reply>
            {
                [Handler]
                public static ValueTask<Reply> HandleAsync(Command c) => default;
            }
            [Middleware]
            public sealed class Validate
            {
                public static {{value}} Before(in Command request) => default;
            }
            """ + Configure("c.UseMiddleware<Validate>();");
        var input = SyncCompilation(code, "Result");
        if (valid)
            Compile(input);
        else
            Assert.Contains(SyncDriver().RunGenerators(input, TestContext.Current.CancellationToken).GetRunResult().Diagnostics,
                d => d.Id == "ZEN2010" && d.Severity == DiagnosticSeverity.Error);
    }
}
