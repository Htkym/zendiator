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

    private const string MoreRequests = """
        public interface IOrder;
        [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
        public sealed class CommandAttribute : Attribute;
        [Command]
        public readonly record struct Add(int Id) : IRequest<int>, IOrder;
        [Command]
        public sealed record Remove(int Id) : IRequest<int>, IOrder;
        [Handler]
        public sealed class Orders : IRequestHandler<Add, int>, IRequestHandler<Remove, int>
        {
            public ValueTask<int> HandleAsync(Add r, CancellationToken token) => new(r.Id);
            public ValueTask<int> HandleAsync(Remove r, CancellationToken token) => new(-r.Id);
        }
        """;

    [Theory]
    [InlineData("")]
    [InlineData("c.ScanHandlers<Orders>();")]
    [InlineData("c.AddModule<Operations>();")]
    public void Generated_union_filters_apply_after_all_registrations(string registrations)
    {
        var source = Imports + TypedRoute + MoreRequests + """
            [ZendiatorModule]
            public sealed class Operations
            {
                public static void Configure(ZendiatorConfiguration c)
                {
                    c.AddHandler<Orders>();
                    c.AddHandler<Receiver>();
                }
            }
            public static class SendOrder
            {
                public static ValueTask<int> Send(Generated.Module.IZendiator mediator, Remove remove)
                {
                    Generated.Module.Change request = remove;
                    Generated.Module.Update other = new Add(21);
                    return remove.Id > 0 ? mediator.SendAsync(request) : mediator.SendAsync(other);
                }
            }
            """ + Configure("""
            c.GenerateRequestUnion("Change", r => r.IsAssignableTo<IOrder>() && r.HasAttribute<CommandAttribute>());
            c.GenerateRequestUnion(when: r => !r.IsAssignableTo<Message>(), name: "Update");
            """ + registrations);
        var input = SyncCompilation(source, "FilterOrders");
        SyncDriver().RunGeneratorsAndUpdateCompilation(input, out var result, out var issues, TestContext.Current.CancellationToken);
        Assert.Empty(issues);
        Assert.DoesNotContain(result.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        foreach (var name in new[] { "Change", "Update" })
        {
            var union = result.GetTypeByMetadataName("App.Generated.Module." + name);
            Assert.NotNull(union);
            Assert.Equal(["Add", "Remove"], union.InstanceConstructors.SelectMany(c => c.Parameters).Select(p => p.Type.Name).Order());
        }
    }

    [Theory]
    [InlineData("c.GenerateRequestUnion(\"Choice\", r => r.IsAssignableTo<Add>());")]
    [InlineData("c.GenerateRequestUnion(\"Choice\", r => true);")]
    [InlineData("c.GenerateRequestUnion(\"Choice\"); c.GenerateRequestUnion(\"Choice\");")]
    [InlineData("c.GenerateRequestUnion(\"Mediator\");")]
    [InlineData("c.GenerateRequestUnion(\"Value\");")]
    [InlineData("c.GenerateRequestUnion(\"Type\");")]
    [InlineData("c.GenerateRequestUnion(\"IServiceProvider\");")]
    [InlineData("c.GenerateRequestUnion(\"a.b\");")]
    [InlineData("c.GenerateRequestUnion(Environment.MachineName);")]
    public void Invalid_request_union_registrations_are_rejected(string registration)
    {
        var source = SyncCompilation(Imports + MoreRequests + Configure(registration), "InvalidSelection");
        Assert.Contains(SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken).GetRunResult().Diagnostics,
            d => d.Id == "ZEN2000" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Inline_unions_dispatch_every_registered_arity()
    {
        var names = Enumerable.Range(1, 8).Select(i => $"Order{i}").ToArray();
        var requests = string.Concat(names.Select(n => TypedRoute.Replace("Message", n).Replace("Receiver", n + "Handler")));
        var unions = string.Concat(Enumerable.Range(3, 6).Select(n =>
            $"[InlineUnion<{string.Join(", ", names.Take(n))}>] public readonly partial struct Choice{n};"));
        var register = string.Concat(Enumerable.Range(3, 6).Select(n => $"c.RequestUnion<Choice{n}>();"));
        var input = SyncCompilation(Imports + requests + unions + Configure(register) + """
            public static class Check
            {
                public static ValueTask<int> Last(Generated.Module.IZendiator mediator)
                {
                    Choice8 order = new Order8(42);
                    return mediator.SendAsync(order);
                }
            }
            """, "Inline");
        Compile(input);
    }

    [Theory]
    [InlineData("Add, Remove, Remove", "public readonly partial struct Choice;")]
    [InlineData("Add, Remove, DateTime", "[InlineUnion<Add, Remove>] public readonly partial struct Choice;")]
    [InlineData("Add, Add", "public readonly partial struct Choice;")]
    [InlineData("IOrder, Remove", "public readonly partial struct Choice;")]
    [InlineData("Add, Remove", "public partial struct Choice;")]
    [InlineData("Add, Remove", "public readonly struct Choice;")]
    [InlineData("Add, Remove", "public readonly partial struct Choice { public int Value => 1; }")]
    [InlineData("Add, Choice", "public readonly partial struct Choice;")]
    public void Invalid_inline_declarations_are_diagnosed_without_a_mediator(string cases, string declaration)
    {
        var source = SyncCompilation(Imports + MoreRequests + $"[InlineUnion<{cases}>]{declaration}", "InvalidDeclaration");
        Assert.Contains(SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken).GetRunResult().Diagnostics,
            d => d.Id == "ZEN2000" && d.GetMessage().Contains("Choice"));
    }

    [Theory]
    [InlineData("string", "IRequest", "IRequestHandler", "ValueTask<string>", "HandleAsync")]
    [InlineData("int", "ISyncRequest", "ISyncRequestHandler", "int", "Handle")]
    public void Automatic_unions_never_silently_drop_incompatible_routes(string result, string request, string contract, string returns, string method)
    {
        var code = Imports + MoreRequests + $$"""
            public sealed record Other : {{request}}<{{result}}>;
            [Handler]
            public sealed class Third : {{contract}}<Other, {{result}}>
            {
                public {{returns}} {{method}}(Other request, CancellationToken token) => default;
            }
            """ + Configure("c.GenerateRequestUnion(\"Choice\");");
        var resultSet = SyncDriver().RunGenerators(SyncCompilation(code, "Mixed"), TestContext.Current.CancellationToken).GetRunResult();
        Assert.Contains(resultSet.Diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains("Choice"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_generated_forms_are_discovered_in_a_contract_assembly(bool referenceAssembly)
    {
        var contract = Imports + MoreRequests + """
            [InlineUnion<Add, Remove>]
            public readonly partial struct Explicit;
            """ + Configure("c.GenerateRequestUnion(\"Selected\");");
        var token = TestContext.Current.CancellationToken;
        SyncDriver().RunGeneratorsAndUpdateCompilation(SyncCompilation(contract, "OrderContracts"),
            out var producer, out var diagnostics, token);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        using var bytes = new MemoryStream();
        var emit = producer.Emit(bytes, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(
            metadataOnly: referenceAssembly, includePrivateMembers: !referenceAssembly), cancellationToken: token);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var consumer = SyncCompilation(Imports.Replace("namespace App;", "using App; namespace Client;") + """
            public static class Calls
            {
                public static ValueTask<int> Run(Generated.Module.IZendiator target, bool useExplicit)
                {
                    Explicit declared = new Add(10);
                    App.Generated.Module.Selected selected = new Remove(11);
                    return useExplicit ? target.SendAsync(declared) : target.SendAsync(selected);
                }
            }
            """ + Configure("""
                c.ScanHandlers<Orders>();
                c.RequestUnion<Explicit>();
                c.RequestUnion<App.Generated.Module.Selected>();
                """), "Consumer").AddReferences(MetadataReference.CreateFromImage(bytes.ToArray()));
        var files = Sources(Compile(consumer));
        Assert.DoesNotContain(files, body => body.Contains("switch (request.Value)"));
    }

    [Fact]
    public void Reference_case_is_non_null_only_after_successful_extraction()
    {
        var code = Imports + MoreRequests + """
            public static class Use
            {
                public static int Read(Generated.Module.Choice request)
                {
                    if (request.TryGetValue(out Remove? item))
                        return item.Id;
                    return item.Id;
                }
            }
            """ + Configure("c.GenerateRequestUnion(\"Choice\");");
        var input = SyncCompilation(code, "NullableCases");
        SyncDriver().RunGeneratorsAndUpdateCompilation(input, out var result, out var issues, TestContext.Current.CancellationToken);
        Assert.Empty(issues);
        var diagnostics = result.GetDiagnostics(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var warning = Assert.Single(diagnostics, d => d.Id == "CS8602");
        Assert.Equal(code.LastIndexOf("item.Id", StringComparison.Ordinal), warning.Location.SourceSpan.Start);
    }

    [Theory]
    [InlineData("public sealed class Choice;")]
    [InlineData("namespace Choice { public sealed class Type; }")]
    public void Generated_type_must_not_collide_with_a_type_or_namespace(string collision)
    {
        var source = SyncCompilation(Imports + MoreRequests + Configure("c.GenerateRequestUnion(\"Choice\");"), "Clash")
            .AddSyntaxTrees(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
                $"namespace App.Generated.Module {{ {collision} }}", SyncParseOptions, "Existing.cs", cancellationToken: TestContext.Current.CancellationToken));
        var result = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken).GetRunResult();
        Assert.Contains(result.Diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains("unused type name"));
    }
}
