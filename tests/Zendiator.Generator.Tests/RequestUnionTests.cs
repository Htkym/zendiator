using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Zendiator.SourceGenerator;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Theory]
    [InlineData("B", "Choice", "c.Handlers<B>(DispatchFamily.SendAsync, typeof(AsyncHandler)); c.Handlers<Choice>(DispatchFamily.SendAsync, typeof(AsyncHandler));", "already has a typed SendAsync route")]
    [InlineData("B", "Choice", "", "case global::UnionContracts.B needs its own typed SendAsync handler route")]
    [InlineData("Different", "Choice", "c.Handlers<Different>(DispatchFamily.SendAsync, typeof(AsyncHandler));", "case global::UnionContracts.Different returns")]
    [InlineData("NoResult", "Choice", "c.Handlers<NoResult>(DispatchFamily.SendAsync, typeof(AsyncHandler));", "case global::UnionContracts.NoResult returns global::System.Threading.Tasks.ValueTask;")]
    [InlineData("Derived", "Choice", "c.Handlers<Derived>(DispatchFamily.SendAsync, typeof(AsyncHandler));", "cases global::UnionContracts.A and global::UnionContracts.Derived overlap")]
    [InlineData("B", "Choice", "c.Handlers<B>(DispatchFamily.SendAsync, typeof(AsyncHandler)); c.RequestUnion<Choice>();", "is declared more than once")]
    [InlineData("B", "GenericChoice<dynamic>", "c.Handlers<B>(DispatchFamily.SendAsync, typeof(AsyncHandler)); c.RequestUnion<GenericChoice<object>>();", "is declared more than once")]
    [InlineData("B", "GenericChoice<Hidden>", "", "must be a closed public C# named union")]
    [InlineData("B", "int", "", "union int must be a C# named union")]
    [InlineData("B", "Choice", "c.Handlers<B>(DispatchFamily.SendSync, typeof(SyncHandler));", "case global::UnionContracts.B needs its own typed SendAsync handler route")]
    [InlineData("B", "Choice", "c.Handlers<B>(DispatchFamily.Stream, typeof(StreamHandler));", "case global::UnionContracts.B needs its own typed SendAsync handler route")]
    [InlineData("InvalidCase", "Choice", "c.Handlers<Different>(DispatchFamily.SendAsync, typeof(AsyncHandler)); c.Handlers<Choice>(DispatchFamily.SendAsync, typeof(AsyncHandler));",
        "case global::UnionContracts.InvalidCase must be a public nonnullable request class or struct",
        "case global::UnionContracts.B needs its own typed SendAsync handler route",
        "case global::UnionContracts.Different returns", "already has a typed SendAsync route")]
    public void Invalid_request_union_blocks_all_composition_output(string secondCase, string union, string registration, params string[] expected)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using UnionContracts;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace UnionTest;

            internal sealed class Hidden;
            [ZendiatorComposition("rejected")]
            public sealed class Rejected;
            [ZendiatorComposition("sibling")]
            public sealed class Sibling;

            public static class Registration
            {
                public static void RegisterRejected(IServiceCollection services) => services.AddZendiator<Rejected>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(AsyncHandler));
                    c.RequestUnion<{{union}}>();
                    {{registration}}
                });

                public static void RegisterSibling(IServiceCollection services) => services.AddZendiator<Sibling>(c =>
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(AsyncHandler)));
            }

            [Handler]
            public sealed class AsyncHandler : IRequestHandler<A, int>, IRequestHandler<B, int>, IRequestHandler<Choice, int>,
                IRequestHandler<Derived, int>, IRequestHandler<Different, string>, IRequestHandler<NoResult>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken ct) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(2);
                public ValueTask<int> HandleAsync(Choice request, CancellationToken ct) => new(3);
                public ValueTask<int> HandleAsync(Derived request, CancellationToken ct) => new(4);
                public ValueTask<string> HandleAsync(Different request, CancellationToken ct) => new("different");
                public ValueTask HandleAsync(NoResult request, CancellationToken ct) => default;
            }

            [Handler]
            public sealed class SyncHandler : ISyncRequestHandler<B, int>
            {
                public int Handle(B request, CancellationToken ct) => 2;
            }

            [Handler]
            public sealed class StreamHandler : IStreamSourceHandler<B, int, StreamHandler.Cursor>
            {
                public ValueTask<Cursor> OpenAsync(B request, CancellationToken ct) => new(new Cursor());

                public sealed class Cursor : IAsyncEnumerator<int>
                {
                    public int Current => 0;
                    public ValueTask<bool> MoveNextAsync() => new(false);
                    public ValueTask DisposeAsync() => default;
                }
            }
            """;
        var extra = secondCase == "InvalidCase" ? """
            [CompilerGenerated] public Choice(B value) => Value = value;
            [CompilerGenerated] public Choice(Different value) => Value = value;
            """ : "";
        var input = Compilation(source).AddReferences(MetadataReference.CreateFromImage(RequestUnionAssembly(secondCase, extra)));
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Equal(expected.Length, diagnostics.Length);
        foreach (var message in expected)
            Assert.Single(diagnostics, diagnostic => diagnostic.GetMessage().Contains(message, StringComparison.Ordinal));
        var rejected = union == "GenericChoice<dynamic>" ? "GenericChoice<object>" : union;
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("ZEN0035", diagnostic.Id);
            Assert.Equal($"c.RequestUnion<{rejected}>()", source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
        });
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "ZEN0035"));

        var files = driver.GetRunResult().Results.Single().GeneratedSources;
        AssertCanonicalOutputRoles(files);
        Assert.DoesNotContain(files, file => file.SourceText.ToString().Contains("UnionTest.Generated.Rejected", StringComparison.Ordinal));
        Assert.NotNull(output.GetTypeByMetadataName("UnionTest.Generated.Sibling.IZendiator"));
        Assert.NotNull(output.GetTypeByMetadataName("UnionTest.Generated.Sibling.Zendiator"));
        Assert.NotNull(output.GetTypeByMetadataName("UnionTest.Generated.Sibling.ZendiatorGeneratedRegistrar"));
    }

    [Theory]
    [InlineData("block", false)]
    [InlineData("block", true)]
    [InlineData("classic", false)]
    [InlineData("classic", true)]
    [InlineData("generic", false)]
    [InlineData("generic", true)]
    public void Request_union_routes_require_registered_handlers(string extensionStyle, bool registerBothCases)
    {
        var request = registerBothCases ? "Choice" : "B";
        var extensions = extensionStyle switch
        {
            "block" => $"extension(Generated.App.IZendiator mediator) {{ public ValueTask<int> SendAsync({request} request, CancellationToken token) => new(-1); }}",
            "classic" => $"public static ValueTask<int> SendAsync(this Generated.App.IZendiator mediator, {request} request, CancellationToken token) => new(-1);",
            "generic" => $"extension<T>(T mediator) {{ public ValueTask<int> SendAsync({request} request, CancellationToken token) => new(-1); }}",
            _ => throw new ArgumentOutOfRangeException(nameof(extensionStyle)),
        };
        var registerB = registerBothCases
            ? "c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));"
            : "";
        var source = $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using UnionContracts;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace UnionExtensionTest;

            [ZendiatorComposition("app")]
            public sealed class App;

            public static class Registration
            {
                public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler));
                    {{registerB}}
                    c.RequestUnion<Choice>();
                });
            }

            [Handler]
            public sealed class CaseHandler : IRequestHandler<A, int>, IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken token) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(2);
            }

            public static class RequestExtensions
            {
                {{extensions}}
            }
            """;
        var input = Compilation(source).AddReferences(MetadataReference.CreateFromImage(RequestUnionAssembly("B")));
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        var files = driver.GetRunResult().Results.Single().GeneratedSources;

        if (registerBothCases)
        {
            Assert.Empty(diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Single(files, file => file.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal));
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("ZEN0035", diagnostic.Id);
        Assert.Contains("case global::UnionContracts.B needs its own typed SendAsync handler route", diagnostic.GetMessage());
        Assert.DoesNotContain(files, file => file.SourceText.ToString().Contains("UnionExtensionTest.Generated.App", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Global_static_underscore_keeps_request_union_and_sibling_routes()
    {
        const string source = """
            global using static UnionImportTest.Globals;

            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using UnionContracts;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace UnionImportTest;

            public static class Globals
            {
                public static int _;
            }

            [ZendiatorComposition("withUnion")]
            public sealed class WithUnion;
            [ZendiatorComposition("sibling")]
            public sealed class Sibling;

            [Handler]
            public sealed class UnionHandler : IRequestHandler<A, int>, IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken ct) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(2);
            }

            [Handler]
            public sealed class SiblingHandler : IRequestHandler<A, int>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken ct) => new(3);
            }

            public static class Dispatch
            {
                public static async Task<(int, int, int)> Run()
                {
                    var services = new ServiceCollection();
                    services.AddZendiator<WithUnion>(c =>
                    {
                        c.RequestUnion<Choice>();
                        c.Handlers<A>(DispatchFamily.SendAsync, typeof(UnionHandler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(UnionHandler));
                    });
                    services.AddZendiator<Sibling>(c =>
                        c.Handlers<A>(DispatchFamily.SendAsync, typeof(SiblingHandler)));

                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var union = scope.ServiceProvider.GetRequiredService<Generated.WithUnion.IZendiator>();
                    var sibling = scope.ServiceProvider.GetRequiredService<Generated.Sibling.IZendiator>();
                    return (await union.SendAsync(new Choice(new A())), await union.SendAsync(new Choice(new B())),
                        await sibling.SendAsync(new A()));
                }
            }
            """;
        var contracts = RequestUnionAssembly("B");
        var input = Compilation(source, "RequestUnionGlobalStaticImport").AddReferences(MetadataReference.CreateFromImage(contracts));
        Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Single(output.GetTypeByMetadataName("UnionImportTest.Generated.Sibling.IZendiator")!.GetMembers("SendAsync"));

        using var consumer = new MemoryStream();
        var emitted = output.Emit(consumer);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        consumer.Position = 0;
        using var contractStream = new MemoryStream(contracts);
        AssemblyLoadContext.Default.LoadFromStream(contractStream);
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("UnionImportTest.Dispatch")!.GetMethod("Run")!;
        Assert.Equal((1, 2, 3), await (Task<(int, int, int)>)run.Invoke(null, null)!);
    }

    [Theory]
    [InlineData(false, false, "case global::Shared.A cannot be named")]
    [InlineData(true, false, "case producer::Shared.A needs its own typed SendAsync handler route")]
    [InlineData(true, true, null)]
    public async Task Request_union_routes_agree_with_the_producer_assembly(bool alias, bool handleProducer, string? expected)
    {
        const string assemblyName = "SharedUnionProducer";
        var contracts = RequestUnionAssembly("B", ns: "Shared", assembly: assemblyName);
        var prefix = alias ? "producer::" : "global::";
        var request = (handleProducer ? prefix : "global::") + "Shared.A";
        var run = handleProducer ? $$"""
            public static async Task<(int, int)> Run()
            {
                var services = new ServiceCollection();
                Register(services);
                await using var provider = services.BuildServiceProvider();
                await using var scope = provider.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                return (await sender.SendAsync(new {{prefix}}Shared.Choice(new {{request}}())),
                    await sender.SendAsync(new {{prefix}}Shared.Choice(new {{prefix}}Shared.B())));
            }
            """ : "";
        var source = $$"""
            {{(alias ? "extern alias producer;" : "")}}
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace Shared { public sealed class A : IRequest<int>; }

            namespace UnionIdentityTest
            {
                [ZendiatorComposition("app")]
                public sealed class App;

                [Handler]
                public sealed class Handler : IRequestHandler<{{request}}, int>, IRequestHandler<{{prefix}}Shared.B, int>
                {
                    public ValueTask<int> HandleAsync({{request}} request, CancellationToken ct) => new(1);
                    public ValueTask<int> HandleAsync({{prefix}}Shared.B request, CancellationToken ct) => new(2);
                }

                public static class Registration
                {
                    public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
                    {
                        c.Handlers<{{request}}>(DispatchFamily.SendAsync, typeof(Handler));
                        c.Handlers<{{prefix}}Shared.B>(DispatchFamily.SendAsync, typeof(Handler));
                        c.RequestUnion<{{prefix}}Shared.Choice>();
                    });

                    {{run}}
                }
            }
            """;
        var reference = MetadataReference.CreateFromImage(contracts);
        if (alias)
            reference = reference.WithAliases(["producer"]);
        var input = Compilation(source, "SharedUnionConsumer").AddReferences(reference);

        if (expected != null)
        {
            AssertRejectedUnion(input, expected, "UnionIdentityTest");
            return;
        }

        Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        using var consumer = new MemoryStream();
        var emitted = output.Emit(consumer);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        consumer.Position = 0;
        using var contractStream = new MemoryStream(contracts);
        AssemblyLoadContext.Default.LoadFromStream(contractStream);
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var dispatch = assembly.GetType("UnionIdentityTest.Registration")!.GetMethod("Run")!;
        Assert.Equal((1, 2), await (Task<(int, int)>)dispatch.Invoke(null, null)!);
    }

    [Theory]
    [InlineData("public Choice(Derived value) => Value = value;", "constructor")]
    [InlineData("internal Choice(Derived value) : this((A)value) { }", null)]
    [InlineData("private Choice(Derived value) : this((A)value) { }", null)]
    [InlineData("public Choice(Derived value, int other) : this((A)value) { }", null)]
    [InlineData("public Choice() : this(new A()) { }", null)]
    [InlineData("[CompilerGenerated] public Choice(in Derived value) => Value = value;", "constructor")]
    [InlineData("[CompilerGenerated] public Choice(ref Derived value) => Value = value;", "constructor")]
    [InlineData("[CompilerGenerated] public Choice(out Derived value) => Value = value = new Derived();", "constructor")]
    [InlineData("[CompilerGenerated] public Choice(params Derived[] values) => Value = values[0];", "constructor")]
    [InlineData("[CompilerGenerated] public Choice(Derived? value = null) => Value = value;", "constructor")]
    [InlineData("[CompilerGenerated] public Choice(Derived value, __arglist) => Value = value;", "constructor")]
    [InlineData("", "read-only", "{ get; set; }")]
    [InlineData("", "compiler-generated getter", "=> stored ?? new B(); private readonly object? stored;", "stored")]
    [InlineData("", "compiler-generated getter", "{ [CompilerGenerated] get => stored; } private readonly object? stored;", "stored")]
    [InlineData("", "compiler-generated getter", "{ [foreignMember::System.Runtime.CompilerServices.CompilerGenerated] get => stored; } private readonly object? stored;", "stored", "foreign")]
    [InlineData("", "compiler-generated getter", "{ [CompilerGenerated(Name = \"Value\")] get => stored; } private readonly object? stored;", "stored", "named")]
    [InlineData("", "compiler-generated getter", "=> stored; private readonly object? stored;", "stored", "missing")]
    public void Metadata_union_shape_is_validated_consistently(string extra, string? expected, string value = "{ get; }",
        string storage = "Value", string? memberMarker = null)
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using UnionContracts;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace UnionShapeTest;

            [ZendiatorComposition("app")]
            public sealed class App;

            [Handler]
            public sealed class Handler : IRequestHandler<A, int>, IRequestHandler<B, int>, IRequestHandler<Derived, int>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken ct) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(2);
                public ValueTask<int> HandleAsync(Derived request, CancellationToken ct) => new(3);
            }

            public static class Registration
            {
                public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Handlers<Derived>(DispatchFamily.SendAsync, typeof(Handler));
                    c.RequestUnion<Choice>();
                });
            }
            """;
        var foreign = memberMarker == "foreign" ? MetadataReference.CreateFromImage(EmitContracts(
            "namespace System.Runtime.CompilerServices; public sealed class CompilerGeneratedAttribute : System.Attribute;",
            "ForeignCompilerGenerated")) : null;
        var local = memberMarker == "named" ? """
            namespace System.Runtime.CompilerServices
            {
                internal sealed class CompilerGeneratedAttribute : Attribute { public string? Name { get; set; } }
            }
            """ : null;
        foreach (var referenceAssembly in new[] { false, true })
        {
            var contracts = RequestUnionAssembly("B", extra, value: value, storage: storage, referenceAssembly: referenceAssembly,
                readonlyValue: memberMarker != null, foreignMemberMarker: foreign, localMemberMarker: local);
            var input = Compilation(source, "UnionShapeConsumer").AddReferences(MetadataReference.CreateFromImage(contracts));
            if (foreign != null)
                input = input.AddReferences(foreign.WithAliases(["foreignMember"]));
            if (expected != null)
            {
                var rejected = AssertRejectedUnion(input, expected, "UnionShapeTest", "c.RequestUnion<Choice>()");
                Assert.Empty(rejected.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
                continue;
            }
            var result = Run(input, true);
            var union = Assert.Single(result.Results.Single().GeneratedSources,
                file => file.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal));
            var dispatch = union.SourceText.ToString();
            Assert.Contains("global::UnionContracts.A item => this.SendAsync", dispatch);
            Assert.Contains("global::UnionContracts.B item => this.SendAsync", dispatch);
            Assert.DoesNotContain("global::UnionContracts.Derived item", dispatch);
        }
    }

    [Net11CompilerTheory]
    [InlineData("attribute")]
    [InlineData("class")]
    [InlineData("struct")]
    public async Task Union_contract_shape_is_validated_in_source_and_metadata(string invalidContract)
    {
        var support = invalidContract == "attribute"
            ? UnionMarkerSource.Replace(" : System.Attribute;", " : System.Attribute { public UnionAttribute() { } public UnionAttribute(int value) { } }",
                StringComparison.Ordinal)
            : UnionMarkerSource;
        var contract = invalidContract == "attribute" ? UnionInterfaceSource :
            $"namespace System.Runtime.CompilerServices; public {invalidContract} IUnion;";
        var source = """
            using Zendiator;
            namespace Producer;
            public sealed class A : IRequest<int>;
            public readonly struct B : IRequest<int>;
            public union Choice(A, B);
            """;
        if (invalidContract == "attribute")
            source = source.Replace("public union Choice", "[System.Runtime.CompilerServices.Union(1)] public union Choice", StringComparison.Ordinal);
        const string consumer = """
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Producer;
            using Zendiator;
            using Zendiator.DependencyInjection;

            [ZendiatorComposition("app")] public sealed class App;
            [Handler]
            public sealed class Handler : IRequestHandler<A, int>, IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken token) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(2);
            }
            public static class Registration
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                    c.RequestUnion<Choice>();
                });
            }
            """;
        string[] producerSources = [support, contract, source];
        var producer = await CompileSdk11(10, producerSources, generate: false);
        AssertSdk11Diagnostics(producer, []);
        foreach (var image in new[] { null, producer.Reference, producer.Implementation })
        {
            var output = await CompileSdk11(10, image == null ? [.. producerSources, consumer] : [consumer], generate: true,
                image == null ? [] : [(image, null)]);
            AssertSdk11Diagnostics(output, [], "ZEN0035: Request union global::Producer.Choice must be");
            Assert.Contains($"Source{(image == null ? 3 : 0)}.cs(21,", output.Messages, StringComparison.Ordinal);
            Assert.DoesNotContain(output.Generated, text => text.Contains("Zendiator.Generated.App", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Metadata_union_without_case_constructors_is_rejected()
    {
        var contracts = ClosedUnionAssembly("EmptyUnionContracts", """
            public sealed class A : IRequest<int>;
            public readonly struct B : IRequest<int>;
            """);
        AssertRejectedUnion(UnionConsumer("EmptyUnionConsumer", contracts),
            "must be a C# named union with declared cases.", "UnionRegression");
    }

    [Net11CompilerFact]
    public async Task Source_union_delegating_constructors_dispatch_declared_cases_and_reject_default()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace System.Runtime.CompilerServices
            {
                [AttributeUsage(AttributeTargets.Struct)]
                internal sealed class UnionAttribute : Attribute;
                internal interface IUnion { object? Value { get; } }
            }

            namespace SourceUnion
            {
                [ZendiatorComposition("app")]
                public sealed class App;
                public sealed record A(int Number) : IRequest<int>;
                public readonly record struct B(int Number) : IRequest<int>;

                public union Choice(A, B)
                {
                    [CompilerGenerated] public Choice(int first, int second) : this(new A(first + second)) { }
                    [CompilerGenerated] public Choice() : this(new B(2)) { }
                    public Choice(short first, short second) : this(new A(first + second)) { }
                    internal Choice(int number) : this(new B(number)) { }
                    private Choice(char digit) : this(new A(digit - '0')) { }
                    public static Choice FromDigit(char digit) => new(digit);
                }

                [Handler]
                public sealed class Handler : IRequestHandler<A, int>, IRequestHandler<B, int>
                {
                    public ValueTask<int> HandleAsync(A request, CancellationToken ct) => new(10 + request.Number);
                    public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(20 + request.Number);
                }

                public static class Dispatch
                {
                    public static async Task<(int[], ArgumentException?)> Run()
                    {
                        var services = new ServiceCollection();
                        services.AddZendiator<App>(c =>
                        {
                            c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                            c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                            c.RequestUnion<Choice>();
                        });
                        await using var provider = services.BuildServiceProvider();
                        await using var scope = provider.CreateAsyncScope();
                        var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                        int[] results =
                        [
                            await sender.SendAsync(new Choice(0, 1)),
                            await sender.SendAsync(new Choice()),
                            await sender.SendAsync(new Choice(3)),
                            await sender.SendAsync(Choice.FromDigit('4')),
                            await sender.SendAsync(new Choice((short)2, (short)3))
                        ];
                        try
                        {
                            await sender.SendAsync(default(Choice));
                            return (results, null);
                        }
                        catch (ArgumentException error)
                        {
                            return (results, error);
                        }
                    }
                }
            }
            """;
        var scratch = Directory.CreateTempSubdirectory("zendiator-source-union-");
        try
        {
            File.WriteAllText(Path.Combine(scratch.FullName, "Source.cs"), source);
            File.WriteAllLines(Path.Combine(scratch.FullName, "compile.rsp"),
            [
                "-nologo", "-langversion:15.0", "-target:library", "-nostdlib+", "-nullable:enable", "-warnaserror+",
                "-features:InterceptorsNamespaces=Zendiator.Generated.Interceptors",
                $"-analyzer:\"{typeof(ZendiatorGenerator).Assembly.Location}\"",
                .. TargetFrameworkReferences(FindTargetingPack(10)!).Cast<PortableExecutableReference>()
                    .Select(reference => $"-reference:\"{reference.FilePath}\""),
                "Source.cs"
            ]);
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = scratch.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(FindNet11Compiler()!);
            start.ArgumentList.Add("-noconfig");
            start.ArgumentList.Add("@compile.rsp");
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));

            using var binary = File.OpenRead(Path.Combine(scratch.FullName, "Source.dll"));
            var assembly = AssemblyLoadContext.Default.LoadFromStream(binary);
            var run = assembly.GetType("SourceUnion.Dispatch")!.GetMethod("Run")!;
            var (results, empty) = await (Task<(int[], ArgumentException?)>)run.Invoke(null, null)!;
            Assert.Equal([11, 22, 23, 14, 15], results);
            Assert.Equal("request", Assert.IsType<ArgumentException>(empty).ParamName);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Request_union_diagnoses_each_case_with_a_shadowed_result_type(bool requestAlsoImplementsShadow)
    {
        const string producer = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading;
            using System.Threading.Tasks;
            using Zendiator;

            namespace System.Runtime.CompilerServices
            {
                internal sealed class UnionAttribute : Attribute;
                internal interface IUnion { object? Value { get; } }
            }

            namespace Shared
            {
                public sealed class Reply;
                public class A : IRequest<Reply>;
                public readonly struct B : IRequest<Reply>;

                [Union]
                public readonly struct Choice<T> : IUnion
                {
                    public object? Value { get; }
                    [CompilerGenerated] public Choice(T value) => Value = value;
                    [CompilerGenerated] public Choice(B value) => Value = value;
                }

                public sealed class Handler<T> : IRequestHandler<T, Reply> where T : IRequest<Reply>
                {
                    public ValueTask<Reply> HandleAsync(T request, CancellationToken ct) => new(new Reply());
                }

                public sealed class BHandler : IRequestHandler<B, Reply>
                {
                    public ValueTask<Reply> HandleAsync(B request, CancellationToken ct) => new(new Reply());
                }
            }
            """;
        var request = requestAlsoImplementsShadow ? "AdditionalA" : "A";
        var consumer = $$"""
            using Microsoft.Extensions.DependencyInjection;
            using Shared;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace Shared { public sealed class Reply; }

            namespace UnionResultTest
            {
                public sealed class AdditionalA : A, IRequest<Reply>;

                [ZendiatorComposition("app")]
                public sealed class App;

                public static class Registration
                {
                    public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
                    {
                        c.Handlers<{{request}}>(DispatchFamily.SendAsync, typeof(Handler<{{request}}>));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(BHandler));
                        c.RequestUnion<Choice<{{request}}>>();
                    });
                }
            }
            """;
        var input = Compilation(consumer).AddReferences(MetadataReference.CreateFromImage(EmitContracts(producer, "UnionResultProducer")));
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out _, out var diagnostics);
        var firstCase = requestAlsoImplementsShadow ? "UnionResultTest.AdditionalA" : "Shared.A";
        Assert.Collection(diagnostics, diagnostic => Check(diagnostic, firstCase), diagnostic => Check(diagnostic, "Shared.B"));
        Assert.DoesNotContain(driver.GetRunResult().Results.Single().GeneratedSources,
            file => file.SourceText.ToString().Contains("UnionResultTest.Generated.App", StringComparison.Ordinal));

        static void Check(Diagnostic diagnostic, string name)
        {
            Assert.Equal("ZEN0035", diagnostic.Id);
            Assert.Contains($"case global::{name} has a SendAsync result that cannot be named unambiguously", diagnostic.GetMessage());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Request_union_rejects_a_foreign_union_marker(bool referenceAssembly)
    {
        const string attribute = """
            namespace System.Runtime.CompilerServices;
            public sealed class UnionAttribute : System.Attribute;
            """;
        var foreign = MetadataReference.CreateFromImage(EmitContracts(attribute, "ForeignUnionMarker"));
        var contracts = RequestUnionAssembly("B", referenceAssembly: referenceAssembly, foreignMarker: foreign);
        var input = UnionConsumer("ForeignUnionConsumer", contracts);
        AssertRejectedUnion(input.AddReferences(foreign.WithAliases(["foreign"])), "must be a C# named union with declared cases", "UnionRegression");
    }

    [Net11ReferenceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Request_union_marker_comes_from_the_producer_framework(bool referenceAssembly)
    {
        var net10 = TargetFrameworkReferences(FindTargetingPack(10)!);
        var net11 = TargetFrameworkReferences(FindTargetingPack(11)!);
        var oldContracts = RequestUnionAssembly("B", referenceAssembly: referenceAssembly, references: net10);
        var consumer = UnionConsumer("MixedUnionConsumer", oldContracts, references: net11);
        Assert.Single(Run(consumer, true).Results.Single().GeneratedSources,
            file => file.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal));

        const string foreignSource = """
            namespace System.Runtime.CompilerServices;
            public sealed class UnionAttribute : System.Attribute;
            """;
        var foreign = MetadataReference.CreateFromImage(EmitContracts(
            Compilation(foreignSource, "Net11ForeignMarker").WithReferences(net11), referenceAssembly));
        var newContracts = RequestUnionAssembly("B", referenceAssembly: referenceAssembly, foreignMarker: foreign,
            references: net11, frameworkMarker: true);
        var invalid = UnionConsumer("Net11FakeUnionConsumer", newContracts, references: net11)
            .AddReferences(foreign.WithAliases(["foreign"]));
        AssertRejectedUnion(invalid, "must be a C# named union with declared cases", "UnionRegression");
    }

    private const string UnionMarkerSource = """
        namespace System.Runtime.CompilerServices;
        [System.AttributeUsage(System.AttributeTargets.Struct)]
        public sealed class UnionAttribute : System.Attribute;
        """;

    private const string UnionInterfaceSource = """
        namespace System.Runtime.CompilerServices;
        public interface IUnion { object? Value { get; } }
        """;

    private const string LocalMemberMarkerSource = """
        namespace System.Runtime.CompilerServices;
        internal sealed class CompilerGeneratedAttribute : System.Attribute
        {
            internal CompilerGeneratedAttribute() { }
        }
        """;

    private const string ProducerUnionSource = """
        using Zendiator;
        namespace Producer
        {
            public sealed class A : IRequest<int>;
            public readonly struct B : IRequest<int>;
            public union Choice(A, B)
            {
                [System.Runtime.CompilerServices.CompilerGenerated] public Choice() : this(new B()) { }
                [System.Runtime.CompilerServices.CompilerGenerated] public Choice(int x, int y) : this(new A()) { }
                public Choice(bool x, bool y) : this(new B()) { }
            }
        }
        """;

    private const string ProducerUnionConsumer = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Producer;
        using Zendiator;
        using Zendiator.DependencyInjection;

        [ZendiatorComposition("app")]
        public sealed class App;

        [Handler]
        public sealed class Handler : IRequestHandler<A, int>, IRequestHandler<B, int>
        {
            public ValueTask<int> HandleAsync(A request, CancellationToken token) => new(1);
            public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(2);
        }

        public static class Calls
        {
            public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
            {
                c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                c.RequestUnion<Choice>();
            });

            public static ValueTask<int> Manual(Choice request, Handler handler) => request switch
            {
                A a => handler.HandleAsync(a, default),
                B b => handler.HandleAsync(b, default),
                _ => throw new ArgumentException(nameof(request))
            };

            public static async Task<int[]> Run()
            {
                var services = new ServiceCollection();
                Register(services);
                await using var provider = services.BuildServiceProvider();
                await using var scope = provider.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<Zendiator.Generated.App.IZendiator>();
                var concrete = (Zendiator.Generated.App.Zendiator)sender;
                Choice reference = new A();
                Choice value = default(B);
                return [await sender.SendAsync(reference), await concrete.SendAsync(value),
                    await sender.SendAsync(new Choice()), await concrete.SendAsync(new Choice(1, 2)),
                    await sender.SendAsync(new Choice(true, false)), await Manual(reference, new Handler()), await Manual(value, new Handler())];
            }
        }
        """;

    [Net11CompilerFact]
    public async Task Producer_contracts_do_not_depend_on_consumer_alias_visibility()
    {
        const string support = """
            namespace System.Runtime.CompilerServices;
            [System.AttributeUsage(System.AttributeTargets.Struct)]
            public sealed class UnionAttribute : System.Attribute;
            public interface IUnion { object? Value { get; } }
            """;
        const string foreign = """
            namespace Producer
            {
                public static class AlienReferences
                {
                    public static alien::System.Runtime.CompilerServices.IUnion? Contract => null;
                    public static alien::System.Runtime.CompilerServices.UnionAttribute? Marker => null;
                }

                [alien::System.Runtime.CompilerServices.UnionAttribute]
                public readonly struct Foreign : global::System.Runtime.CompilerServices.IUnion
                {
                    public object? Value { get; }
                    [global::System.Runtime.CompilerServices.CompilerGenerated] public Foreign(A value) => Value = value;
                    [global::System.Runtime.CompilerServices.CompilerGenerated] public Foreign(B value) => Value = value;
                }
            }
            """;
        const string rejected = """
            using Microsoft.Extensions.DependencyInjection;
            using Producer;
            using Zendiator;
            using Zendiator.DependencyInjection;
            [ZendiatorComposition("rejected")]
            public sealed class Rejected;
            public static class Bad
            {
                public static void Register(IServiceCollection services) => services.AddZendiator<Rejected>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                    c.RequestUnion<Foreign>();
                });
            }
            """;
        var contracts = await CompileSdk11(10, [support], generate: false);
        var alien = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource], generate: false);
        var producer = await CompileSdk11(10, ["extern alias alien;\n" + ProducerUnionSource + foreign], generate: false,
            (contracts.Implementation, null), (alien.Implementation, "alien"));
        Assert.True(producer.ExitCode == 0, producer.Messages);
        foreach (var image in new[] { producer.Reference, producer.Implementation })
        {
            var hash = System.Security.Cryptography.SHA256.HashData(image);
            foreach (var alias in new[] { null, "support" })
            {
                var output = await CompileSdk11(11, [ProducerUnionConsumer, rejected], generate: true,
                    (image, null), (contracts.Implementation, alias), (alien.Implementation, null));
                Assert.Equal(1, output.ExitCode);
                Assert.Contains("ZEN0035: Request union global::Producer.Foreign must be a C# named union", output.Messages);
                Assert.DoesNotContain("error CS", output.Messages);
                Assert.Single(output.Generated, source => source.Contains(" SendAsync(global::Producer.Choice request,"));
                Assert.DoesNotContain(output.Generated, source => source.Contains(".Generated.Rejected", StringComparison.Ordinal));
                Assert.Equal(hash, System.Security.Cryptography.SHA256.HashData(image));
            }
        }
        var valid = await CompileSdk11(10, [ProducerUnionConsumer], generate: true,
            (producer.Reference, null), (contracts.Implementation, "support"), (alien.Implementation, null));
        var results = await RunSdk11(valid, contracts.Implementation, alien.Implementation, producer.Implementation);
        Assert.Equal([1, 2, 2, 1, 2, 1, 2], results);
    }

    [Net11CompilerTheory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Modern_producers_can_use_each_local_contract_independently(bool localUnionMarker, bool localContract, bool localMemberMarker)
    {
        const string contracts = """
            using Zendiator;
            namespace Producer;
            public sealed class A<T> : IRequest<int>;
            public readonly struct B : IRequest<int>;
            public static class Container<T>
            {
                public union Choice(A<T>, B);
            }
            """;
        const string localUnionAttribute = """
            namespace System.Runtime.CompilerServices;
            internal sealed class UnionAttribute : System.Attribute
            {
                internal UnionAttribute() { }
            }
            """;
        const string consumer = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Producer;
            using Zendiator;
            using Zendiator.DependencyInjection;
            using A = Producer.A<Input>;
            using Choice = Producer.Container<Input>.Choice;

            public sealed class Input;
            [ZendiatorComposition("app")]
            public sealed class App;

            [Handler]
            public sealed class Handler : IRequestHandler<A, int>, IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken token) => new(11);
                public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(23);
            }

            public static class Calls
            {
                public static async Task Main()
                {
                    var services = new ServiceCollection();
                    services.AddZendiator<App>(c =>
                    {
                        c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                        c.RequestUnion<Choice>();
                    });
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Zendiator.Generated.App.IZendiator>();
                    var concrete = (Zendiator.Generated.App.Zendiator)sender;
                    Choice reference = new A();
                    Choice value = default(B);
                    Console.WriteLine(await sender.SendAsync(reference));
                    Console.WriteLine(await concrete.SendAsync(value));
                    try
                    {
                        await sender.SendAsync(default(Choice));
                    }
                    catch (ArgumentException error)
                    {
                        Console.WriteLine(error.ParamName);
                    }
                }
            }
            """;
        var sources = new List<string> { contracts };
        if (localUnionMarker)
            sources.Add(localUnionAttribute);
        if (localContract)
            sources.Add("namespace System.Runtime.CompilerServices; public interface IUnion;");
        if (localMemberMarker)
            sources.Add(LocalMemberMarkerSource);

        var producer = await CompileSdk11(11, [.. sources], generate: false);
        AssertSdk11Diagnostics(producer, []);
        foreach (var image in new[] { null, producer.Reference, producer.Implementation })
        {
            var output = await CompileSdk11(11, image == null ? [.. sources, consumer] : [consumer, LocalMemberMarkerSource],
                generate: true, "UnionConsumer", image == null ? [] : [(image, null)], executable: true);
            AssertSdk11Diagnostics(output, []);
            Assert.Single(output.Generated, source => source.Contains("public partial interface IZendiator", StringComparison.Ordinal) &&
                source.Contains(" SendAsync(global::Producer.Container<global::Input>.Choice request,", StringComparison.Ordinal));
            var results = await RunModernConsumer(output, image == null ? null : producer);
            Assert.Equal(["11", "23", "request"], results);
        }
    }

    private const string StoredCaseRequests = """
        using Zendiator;
        namespace Producer;
        public sealed class A : IRequest<int> { public int Value { get; init; } }
        public readonly struct B : IRequest<int> { public int Value { get; init; } }
        """;

    private const string StoredCaseConsumer = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Producer;
        using Zendiator;
        using Zendiator.DependencyInjection;

        [ZendiatorComposition("app")] public sealed class App;

        [Handler]
        public sealed class Handler : IRequestHandler<A, int>, IRequestHandler<B, int>
        {
            public static int References;
            public static int Values;
            public ValueTask<int> HandleAsync(A request, CancellationToken token) { References++; return new(request.Value); }
            public ValueTask<int> HandleAsync(B request, CancellationToken token) { Values++; return new(20 + request.Value); }
        }

        public static class Calls
        {
            public static async Task Main()
            {
                var services = new ServiceCollection();
                services.AddZendiator<App>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                    c.RequestUnion<Choice>();
                });
                await using var provider = services.BuildServiceProvider();
                await using var scope = provider.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<Zendiator.Generated.App.IZendiator>();
                var concrete = (Zendiator.Generated.App.Zendiator)sender;
                var reference = new A { Value = 17 };
                var value = default(B);
                Console.WriteLine(await sender.SendAsync(reference));
                Console.WriteLine(await concrete.SendAsync(value));
                Console.WriteLine(await sender.SendAsync(new Choice(reference)));
                Console.WriteLine(await concrete.SendAsync(new Choice(value)));
                try
                {
                    _ = sender.SendAsync(default(Choice));
                    throw new InvalidOperationException("Default did not throw synchronously.");
                }
                catch (ArgumentException error) when (error.GetType() == typeof(ArgumentException))
                {
                    Console.WriteLine(error.ParamName);
                }
                Console.WriteLine($"{Handler.References}/{Handler.Values}");
            }
        }
        """;

    [Net11CompilerTheory]
    [InlineData("inherited")]
    [InlineData("direct")]
    [InlineData("producer-local")]
    public async Task Producer_contract_is_resolved_among_multiple_implemented_union_interfaces(string placement)
    {
        var local = placement == "producer-local";
        var shim = local ? null : await CompileSdk11(10, [UnionInterfaceSource], generate: false);
        if (shim != null)
            AssertSdk11Diagnostics(shim, []);
        var alias = local ? "framework" : "shim";
        var shimName = alias + "::System.Runtime.CompilerServices.IUnion";
        var declaration = placement == "inherited"
            ? $"public interface Inherited : {shimName}; public union Choice(A, B) : Inherited;"
            : $"public union Choice(A, B) : {shimName};";
        var source = $"extern alias {alias};\n" + StoredCaseRequests + "\n" + declaration;
        string[] sources = local ? [source, UnionInterfaceSource] : [source];
        (byte[] Image, string? Alias)[] references = shim == null ? [] : [(shim.Implementation, alias)];
        var producer = await CompileSdk11(11, sources, generate: false, "MultipleUnionContracts", references, executable: false, frameworkAlias: local);
        AssertSdk11Diagnostics(producer, []);
        foreach (var image in new[] { null, producer.Reference, producer.Implementation })
        {
            var result = await CompileSdk11(11, image == null ? [.. sources, StoredCaseConsumer] : [StoredCaseConsumer],
                generate: true, "MultipleUnionInterfaces", image == null ? references : [(image, null), .. references], executable: true, frameworkAlias: local);
            AssertSdk11Diagnostics(result, []);
            Assert.Equal(["17", "20", "17", "20", "request", "2/2"], await RunModernConsumer(result, image == null ? null : producer, shim == null ? [] : [shim]));
        }
    }

    [Net11CompilerTheory]
    [InlineData("source")]
    [InlineData("reference")]
    [InlineData("implementation")]
    public async Task Downlevel_union_uses_the_implemented_interface_paired_with_its_marker(string placement)
    {
        var support = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource], generate: false);
        var shim = await CompileSdk11(10, [UnionInterfaceSource], generate: false);
        AssertSdk11Diagnostics(support, []);
        AssertSdk11Diagnostics(shim, []);
        foreach (var extraInterface in new[] { false, true })
        {
            var source = extraInterface
                ? "extern alias shim;\n" + StoredCaseRequests + "\npublic union Choice(A, B) : shim::System.Runtime.CompilerServices.IUnion;"
                : StoredCaseRequests + "\npublic union Choice(A, B);";
            var references = new[] { (support.Implementation, (string?)null), (shim.Implementation, "shim") };
            var producer = await CompileSdk11(10, [source], generate: false, references);
            AssertSdk11Diagnostics(producer, []);
            var result = placement == "source"
                ? await CompileSdk11(10, [source, StoredCaseConsumer], generate: true, "DownlevelConsumer", references, executable: true)
                : await CompileSdk11(11, [StoredCaseConsumer], generate: true, "DownlevelConsumer",
                    [(placement == "reference" ? producer.Reference : producer.Implementation, null), (support.Implementation, "support"), .. references.Skip(1)], executable: true);
            AssertSdk11Diagnostics(result, []);
            Assert.Equal(["17", "20", "17", "20", "request", "2/2"], await RunModernConsumer(result, placement == "source" ? null : producer, support, shim));
        }
    }

    [Net11CompilerTheory]
    [InlineData("get;", false, false)]
    [InlineData("get => field;", false, false)]
    [InlineData("get;", true, true)]
    [InlineData("get;", true, false)]
    public async Task Field_backed_union_validates_constructor_markers_independently(string getter, bool markA, bool markB)
    {
        const string compilerGenerated = "[System.Runtime.CompilerServices.CompilerGenerated] ";
        var source = StoredCaseRequests + "\n" + $$"""
            [System.Runtime.CompilerServices.Union]
            public readonly struct Choice : System.Runtime.CompilerServices.IUnion
            {
                public object? Value { {{getter}} }
                {{(markA ? compilerGenerated : "")}}public Choice(A value) => Value = value;
                {{(markB ? compilerGenerated : "")}}public Choice(B value) => Value = value;
            }
            """;
        var producer = await CompileSdk11(11, [source], generate: false);
        AssertSdk11Diagnostics(producer, []);
        foreach (var image in new[] { null, producer.Reference, producer.Implementation })
        {
            var result = image == null
                ? await CompileSdk11(11, [source, StoredCaseConsumer], generate: true, "FieldBackedConsumer", [], executable: true)
                : await CompileSdk11(11, [StoredCaseConsumer], generate: true, "FieldBackedConsumer", [(image, null)], executable: true);
            if (markA != markB)
            {
                AssertSdk11Diagnostics(result, ["CS0234", "CS0234"],
                    $"ZEN0035: Request union global::Producer.Choice has an unsupported constructor Producer.Choice.Choice(Producer.{(markA ? "B" : "A")})");
                Assert.DoesNotContain(result.Generated, generated => generated.Contains("namespace Zendiator.Generated.App", StringComparison.Ordinal));
                continue;
            }
            AssertSdk11Diagnostics(result, []);
            Assert.Single(result.Generated, generated => generated.Contains("public partial interface IZendiator", StringComparison.Ordinal) &&
                generated.Contains("SendAsync(global::Producer.Choice request,", StringComparison.Ordinal));
            Assert.Equal(["17", "20", "17", "20", "request", "2/2"], await RunModernConsumer(result, image == null ? null : producer));
        }
    }

    [Net11CompilerFact]
    public async Task Union_forwarding_uses_stored_case_when_reference_assemblies_cannot_distinguish_constructors()
    {
        const string unusableMarker = """
            namespace System.Runtime.CompilerServices;
            internal sealed class CompilerGeneratedAttribute(int unused) : System.Attribute
            {
                public int Value { get; } = unused;
            }
            """;
        const string named = "public union Choice(A, B);";
        const string handwritten = """
            [System.Runtime.CompilerServices.Union]
            public struct Choice : System.Runtime.CompilerServices.IUnion
            {
                public object? Value { get; }
                public Choice(A value) => Value = value;
                public Choice(B value) => Value = value;
            }
            """;
        var wrong = handwritten.Replace("Choice(A value) => Value = value", "Choice(A value) => Value = new B()", StringComparison.Ordinal);
        var requests = StoredCaseRequests.Replace("sealed class A", "readonly struct A", StringComparison.Ordinal);
        const string name = "UnionConstructorWitness";
        byte[]? reference = null;
        foreach (var declaration in new[] { named, handwritten, wrong })
        {
            var source = requests + "\n" + declaration;
            var producer = await CompileSdk11(11, [source, unusableMarker], generate: false, name, [], executable: false, deterministic: true);
            AssertSdk11Diagnostics(producer, []);
            reference ??= producer.Reference;
            Assert.Equal(reference, producer.Reference);
            foreach (var image in new[] { null, producer.Reference, producer.Implementation })
            {
                var result = await CompileSdk11(11, image == null ? [source, unusableMarker, StoredCaseConsumer] : [StoredCaseConsumer],
                    generate: true, "StoredCaseConsumer", image == null ? [] : [(image, null)], executable: true);
                AssertSdk11Diagnostics(result, []);
                string[] expected = declaration == wrong ? ["17", "20", "20", "20", "request", "1/3"] : ["17", "20", "17", "20", "request", "2/2"];
                Assert.Equal(expected, await RunModernConsumer(result, image == null ? null : producer));
            }
        }
    }

    [Net11CompilerFact]
    public async Task Downlevel_producers_can_use_split_and_forwarded_contracts()
    {
        var marker = await CompileSdk11(10, [UnionMarkerSource], generate: false);
        var contract = await CompileSdk11(10, [UnionInterfaceSource], generate: false);
        var split = await CompileSdk11(10, [ProducerUnionSource], generate: false, (marker.Implementation, null), (contract.Implementation, null));
        Assert.True(split.ExitCode == 0, split.Messages);

        var providerA = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource], generate: false);
        var previous = await CompileSdk11(10, [ProducerUnionSource], generate: false, (providerA.Implementation, null));
        Assert.True(previous.ExitCode == 0, previous.Messages);
        var providerB = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource], generate: false);
        var forwarder = await CompileSdk11(10, ["""
            [assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(System.Runtime.CompilerServices.UnionAttribute))]
            [assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(System.Runtime.CompilerServices.IUnion))]
            """], generate: false, providerA.Name, (providerB.Implementation, null));
        Assert.True(forwarder.ExitCode == 0, forwarder.Messages);

        foreach (var image in new[] { split.Reference, split.Implementation })
        {
            var result = await CompileSdk11(11, [ProducerUnionConsumer], generate: true,
                (image, null), (marker.Implementation, "marker"), (contract.Implementation, "contract"));
            Assert.True(result.ExitCode == 0, result.Messages);
        }
        foreach (var image in new[] { previous.Reference, previous.Implementation })
        {
            var result = await CompileSdk11(11, [ProducerUnionConsumer], generate: true,
                (image, null), (forwarder.Implementation, "forwarder"), (providerB.Implementation, "target"));
            Assert.True(result.ExitCode == 0, result.Messages);
        }
    }

    [Fact]
    public void Producer_contract_resolution_rejects_an_ambiguous_or_missing_marker()
    {
        var marker = MetadataReference.CreateFromImage(EmitContracts(UnionMarkerSource, "ActualUnionMarker")).WithAliases(["actual"]);
        var competing = MetadataReference.CreateFromImage(EmitContracts(UnionMarkerSource, "CompetingUnionMarker")).WithAliases(["competing"]);
        var source = "extern alias actual;\nextern alias competing;\n" + ClosedUnionSource("""
            public sealed class A : IRequest<int>;
            public readonly struct B : IRequest<int>;
            """, ["A", "B"])
            .Replace("internal sealed class UnionAttribute : Attribute;", "", StringComparison.Ordinal)
            .Replace("[Union]", "[actual::System.Runtime.CompilerServices.UnionAttribute]", StringComparison.Ordinal)
            .Replace("public object? Value { get; }", """
                public object? Value { get; }
                public static competing::System.Runtime.CompilerServices.UnionAttribute? OtherMarker => null;
                """, StringComparison.Ordinal);
        var producer = Compilation(source, "AmbiguousContracts").AddReferences(marker, competing);
        foreach (var reference in new[] { false, true })
        {
            var consumer = UnionConsumer("AmbiguousConsumer", EmitContracts(producer, reference)).AddReferences(competing);
            AssertRejectedUnion(consumer.AddReferences(marker), "must be a C# named union with declared cases", "UnionRegression");
            AssertRejectedUnion(consumer, "must be a C# named union with declared cases", "UnionRegression");
        }
    }

    [Net11CompilerFact]
    public async Task Request_union_uses_namespace_scoped_aliases_for_the_actual_case_and_response_symbols()
    {
        const string response = "namespace @event; public sealed record Reply(int Value);";
        const string producer = """
            extern alias answer;
            using Zendiator;
            using Reply = answer::@event.Reply;
            namespace Lib.Contracts.@event;
            public sealed class A : IRequest<Reply>;
            public readonly struct B : IRequest<Reply>;
            public union Choice(A, B);
            """;
        const string consumer = """
            global using My = System.String;
            global using Unused = System.Decimal;
            namespace Lib { public sealed class Contracts; }
            namespace @event { public sealed class Reply; }

            namespace AliasedConsumer
            {
                extern alias My;
                extern alias answer;
                using A = My::Lib.Contracts.@event.A;
                using B = My::Lib.Contracts.@event.B;
                using Choice = My::Lib.Contracts.@event.Choice;
                using Reply = answer::@event.Reply;
                using System.Threading;
                using System.Threading.Tasks;
                using Microsoft.Extensions.DependencyInjection;
                using Zendiator;
                using Zendiator.DependencyInjection;

                [ZendiatorComposition("app")]
                public sealed class App;

                [Handler]
                public sealed class Handler : IRequestHandler<A, Reply>, IRequestHandler<B, Reply>
                {
                    public ValueTask<Reply> HandleAsync(A request, CancellationToken token) => new(new Reply(1));
                    public ValueTask<Reply> HandleAsync(B request, CancellationToken token) => new(new Reply(2));
                }

                public static class Calls
                {
                    public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
                    {
                        c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                        c.RequestUnion<Choice>();
                    });
                    public static async Task<int> Interface(Generated.App.IZendiator mediator) => (await mediator.SendAsync((Choice)new A())).Value;
                    public static async Task<int> Concrete(Generated.App.Zendiator mediator) => (await mediator.SendAsync((Choice)new B())).Value;
                }
            }
            """;
        var responseImage = await CompileSdk11(11, [response], generate: false);
        var producerImage = await CompileSdk11(11, [producer], generate: false, (responseImage.Reference, "answer"));
        Assert.True(producerImage.ExitCode == 0, producerImage.Messages);
        var unused = await CompileSdk11(11, ["public sealed class UnusedReference;"], generate: false);
        foreach (var (image, alias) in new[] { (producerImage.Reference, "My"), (producerImage.Implementation, "global,My") })
        {
            var result = await CompileSdk11(11, [consumer], generate: true,
                (image, alias), (responseImage.Implementation, "answer"), (unused.Implementation, "Unused"));
            Assert.True(result.ExitCode == 0, result.Messages);
            var union = Assert.Single(result.Generated, source => source.Contains("return request.Value switch", StringComparison.Ordinal));
            Assert.Contains("My::Lib.Contracts.@event.Choice", union);
            Assert.Contains("answer::@event.Reply", union);
            Assert.DoesNotContain(result.Generated, source => source.Contains("extern alias Unused;", StringComparison.Ordinal));
            Assert.Equal(2, result.Generated.Count(source => source.Contains(" Intercept(this ", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void Union_and_case_routes_bind_the_real_framework_cancellation_token()
    {
        var input = UnionConsumer("AliasedTokenConsumer", RequestUnionAssembly("B"));
        var source = input.SyntaxTrees.Single();
        var text = "extern alias framework;\nusing Token = framework::System.Threading.CancellationToken;\n" +
            source.ToString().Replace(" CancellationToken ", " Token ", StringComparison.Ordinal);
        input = input.ReplaceSyntaxTree(source, CSharpSyntaxTree.ParseText(text, SyncParseOptions))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("namespace System.Threading; public readonly struct CancellationToken;", SyncParseOptions));
        var core = input.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        var reference = input.References.Single(item => SymbolEqualityComparer.Default.Equals(input.GetAssemblyOrModuleSymbol(item), core));
        input = input.ReplaceReference(reference, reference.WithAliases(["global", "framework"]));
        Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        EmitContracts(output, referenceAssembly: false);
        foreach (var method in output.GetTypeByMetadataName("UnionRegression.Generated.App.IZendiator")!.GetMembers("SendAsync").OfType<IMethodSymbol>())
            Assert.Equal(core.Identity, method.Parameters[1].Type.ContainingAssembly.Identity);
    }

    [Theory]
    [InlineData("namespace UnionRegression.Generated { public class @nint; public class @nuint; }")]
    [InlineData("global using Imported; namespace Imported { public class @nint; public class @nuint; }")]
    [InlineData("global using static ImportedHost; public static class ImportedHost { public class @nint; public class @nuint; }")]
    public void Union_case_routes_bind_real_native_integers_when_system_types_are_shadowed(string shadowing)
    {
        var contracts = ClosedUnionAssembly("NativeShadowingContracts", """
            public sealed class Box<T> : IRequest<int>;
            public readonly struct B : IRequest<int>;
            """, "Box<(nint, nuint)>", "B");
        var input = UnionConsumer("NativeShadowingConsumer", contracts, """
            c.Handlers<Box<(nint, nuint)>>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
            """, """
            public sealed class CaseHandler : IRequestHandler<Box<(nint, nuint)>, int>, IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(Box<(nint, nuint)> request, CancellationToken ct) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(2);
            }
            """).AddSyntaxTrees(CSharpSyntaxTree.ParseText(shadowing +
                "\nnamespace System { public readonly struct IntPtr; public readonly struct UIntPtr; }", SyncParseOptions));
        var source = input.SyntaxTrees.First();
        var text = source.ToString().Replace("namespace UnionRegression;", """
            namespace UnionRegression;

            using @nint = global::System;
            using @nuint = global::System;
            """, StringComparison.Ordinal);
        input = input.ReplaceSyntaxTree(source, CSharpSyntaxTree.ParseText(text, SyncParseOptions));
        Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        EmitContracts(output, referenceAssembly: false);
        var sender = output.GetTypeByMetadataName("UnionRegression.Generated.App.IZendiator")!;
        var method = sender.GetMembers("SendAsync").OfType<IMethodSymbol>().Single(member => member.Parameters[0].Type.Name == "Box");
        var arguments = (INamedTypeSymbol)((INamedTypeSymbol)method.Parameters[0].Type).TypeArguments.Single();
        Assert.Equal([SpecialType.System_IntPtr, SpecialType.System_UIntPtr], arguments.TupleElements.Select(element => element.Type.SpecialType));
    }

    [Fact]
    public void Escaped_cases_and_an_ordinary_open_route_preserve_keywords_and_native_constraints()
    {
        string[] cases = ["@union", "@closed", "@file", "@scoped", "@required", "@record", "@nint", "@dynamic"];
        var contracts = ClosedUnionAssembly("KeywordCases",
            string.Join("\n", cases.Select(name => $"public readonly struct {name} : IRequest<int>;")), cases);
        var qualified = cases.Select(name => "global::UnionContracts." + name).ToArray();
        var routes = string.Join("\n", qualified.Select(name => $"c.Handlers<{name}>(DispatchFamily.SendAsync, typeof(CaseHandler));"));
        var interfaces = string.Join(", ", qualified.Select(name => $"IRequestHandler<{name}, int>"));
        var handlers = string.Join("\n", qualified.Select((name, index) => $"public ValueTask<int> HandleAsync({name} request, CancellationToken ct) => new({index});"));
        var input = UnionConsumer("KeywordConsumer", contracts, routes, $$"""
            public sealed class CaseHandler : {{interfaces}}
            {
                {{handlers}}
            }

            public interface INative<T, U>;
            public readonly struct Native : INative<System.IntPtr, System.UIntPtr>;
            public sealed class Open<@nint, @required> : IRequest<int>
                where @nint : unmanaged, INative<System.IntPtr, System.UIntPtr> where @required : notnull;
            [Handler]
            public sealed class OpenHandler<@nint, @required> : IRequestHandler<Open<@nint, @required>, int>
                where @nint : unmanaged, INative<System.IntPtr, System.UIntPtr> where @required : notnull
            {
                public ValueTask<int> HandleAsync(Open<@nint, @required> request, CancellationToken token) => new(1);
            }
            [ZendiatorComposition("plain")]
            public sealed class Plain;
            public static class Calls
            {
                public static void RegisterPlain(IServiceCollection services) => services.AddZendiator<Plain>(c =>
                    c.Handlers(typeof(Open<,>), DispatchFamily.SendAsync, typeof(OpenHandler<,>)));
                public static ValueTask<int> Union(Generated.App.IZendiator sender) => sender.SendAsync(new Choice(new @union()));
                public static ValueTask<int> Open(Generated.Plain.Zendiator sender) => sender.SendAsync(new Open<Native, string>());
            }
            """).AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                global using @nint = System.String;
                global using @nuint = System.Decimal;
                global using @var = System.String;
                """, SyncParseOptions));
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        EmitContracts(output, referenceAssembly: false);
        var sources = driver.GetRunResult().Results.Single().GeneratedSources;
        var union = Assert.Single(sources, source => source.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal));
        Assert.All(cases, name => Assert.Contains("global::UnionContracts." + name + " item", union.SourceText.ToString()));
        var interceptor = Assert.Single(sources, source => source.HintName.StartsWith("Zendiator.Dispatch.", StringComparison.Ordinal) &&
            source.SourceText.ToString().Contains(".Generated.Plain.Zendiator mediator"));
        Assert.Contains("unmanaged, global::UnionRegression.INative<global::System.IntPtr, global::System.UIntPtr>", interceptor.SourceText.ToString());
        Assert.Contains(": notnull", interceptor.SourceText.ToString());
    }

    [Net11CompilerFact]
    public async Task Source_union_and_typed_routes_bind_intrinsic_keywords_in_generated_namespaces()
    {
        const string types = "public class @dynamic; public class @var; public class @nint; public class @nuint;";
        string[] shadowing =
        [
            "namespace Consumer.AppSpace { " + types + " }",
            "namespace Consumer { " + types + " }",
            "namespace Consumer.AppSpace.Generated.App { " + types + " }",
            "namespace Zendiator.Generated.Interceptors { " + types + " }",
            types,
            "global using @dynamic = System.Object; global using @var = System.String;",
            "global using Imported; namespace Imported { " + types + " }",
            "global using static ImportedHost; public static class ImportedHost { " + types + " }"
        ];
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Requests;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace Requests
            {
                using @dynamic = global::System;
                using @nint = global::System;
                using @nuint = global::System;

                public union Choice(Box<dynamic>, Numbers<dynamic, nint, nuint>);
                public sealed record Reply<T>(T Payload, nint Signed, nuint Unsigned);
                public sealed record Box<T>(T Payload) : IRequest<Reply<T>>;
                public readonly record struct Numbers<T, S, U>(T Payload, S Signed, U Unsigned) : IRequest<Reply<T>>;

                [Handler]
                public sealed class Handler<T> : IRequestHandler<Box<T>, Reply<T>>, IRequestHandler<Numbers<T, nint, nuint>, Reply<T>>
                {
                    public ValueTask<Reply<T>> HandleAsync(Box<T> request, CancellationToken token) =>
                        ValueTask.FromResult(new Reply<T>(request.Payload, 1, 2));
                    public ValueTask<Reply<T>> HandleAsync(Numbers<T, nint, nuint> request, CancellationToken token) =>
                        ValueTask.FromResult(new Reply<T>(request.Payload, request.Signed, request.Unsigned));
                }
            }

            namespace Consumer.AppSpace
            {
                using @dynamic = global::System;

                [ZendiatorComposition("app")]
                public sealed class App;

                public static class Composition
                {
                    public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
                    {
                        c.Handlers<Box<object>>(DispatchFamily.SendAsync, typeof(Handler<object>));
                        c.Handlers<Numbers<dynamic, IntPtr, UIntPtr>>(DispatchFamily.SendAsync, typeof(Handler<dynamic>));
                        c.RequestUnion<Choice>();
                    });
                }
            }

            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    ServiceCollection services = new();
                    Consumer.AppSpace.Composition.Register(services);
                    await using ServiceProvider provider = services.BuildServiceProvider();
                    await using AsyncServiceScope scope = provider.CreateAsyncScope();
                    Consumer.AppSpace.Generated.App.IZendiator sender =
                        scope.ServiceProvider.GetRequiredService<Consumer.AppSpace.Generated.App.IZendiator>();
                    Consumer.AppSpace.Generated.App.Zendiator concrete = (Consumer.AppSpace.Generated.App.Zendiator)sender;
                    Choice reference = new Box<object>("four");
                    Choice value = new Numbers<object, IntPtr, UIntPtr>("value", 3, 5);
                    return [((string)(await sender.SendAsync(reference)).Payload).Length,
                        (int)(await concrete.SendAsync(value)).Signed,
                        (int)(await sender.SendAsync(new Numbers<object, IntPtr, UIntPtr>("seven!!", 6, 7))).Payload.Length,
                        ((string)(await concrete.SendAsync(new Box<object>("a"))).Payload).Length];
                }
            }
            """;
        foreach (var declarations in shadowing)
        {
            var result = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource, source, declarations], generate: true);
            var values = await RunSdk11(result);
            Assert.Equal([4, 3, 7, 1], values);
            Assert.Single(result.Generated, text => text.Contains("SendAsync(global::Requests.Choice request,"));
            Assert.Contains(result.Generated, text => text.Contains("namespace Zendiator.Generated.Interceptors") &&
                text.Contains("dynamic", StringComparison.Ordinal));
        }
    }

    [Net11CompilerFact]
    public async Task Global_imports_preserve_intrinsic_and_qualified_union_cases_in_source_and_metadata()
    {
        const string producer = """
            using Zendiator;

            namespace Requests
            {
                using @dynamic = global::System;

                public union U(Box<dynamic>, B);
                public union Qualified(Box<dynamic>, global::Imported.@dynamic);
                public sealed record Box<T>(T Value) : IRequest<int>;
                public readonly record struct B : IRequest<int>;
            }

            namespace Imported
            {
                public sealed class @dynamic : IRequest<int>;
                public sealed class @var;
            }

            public static class ImportedHost
            {
                public sealed class @dynamic;
                public sealed class @var;
            }
            """;
        const string consumer = """
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Requests;
            using Zendiator;
            using Zendiator.DependencyInjection;

            [ZendiatorComposition("app")]
            public sealed class App;

            [Handler]
            public sealed class Handler : IRequestHandler<Box<object>, int>, IRequestHandler<B, int>,
                IRequestHandler<global::Imported.@dynamic, int>
            {
                public ValueTask<int> HandleAsync(Box<object> request, CancellationToken token) => new((int)request.Value);
                public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(2);
                public ValueTask<int> HandleAsync(global::Imported.@dynamic request, CancellationToken token) => new(3);
            }

            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    ServiceCollection services = new();
                    services.AddZendiator<App>(c =>
                    {
                        c.Handlers<Box<object>>(DispatchFamily.SendAsync, typeof(Handler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                        c.Handlers<global::Imported.@dynamic>(DispatchFamily.SendAsync, typeof(Handler));
                        c.RequestUnion<U>();
                        c.RequestUnion<Qualified>();
                    });

                    await using ServiceProvider provider = services.BuildServiceProvider();
                    await using AsyncServiceScope scope = provider.CreateAsyncScope();
                    global::Zendiator.Generated.App.IZendiator sender =
                        scope.ServiceProvider.GetRequiredService<global::Zendiator.Generated.App.IZendiator>();
                    global::Zendiator.Generated.App.Zendiator concrete = (global::Zendiator.Generated.App.Zendiator)sender;
                    return [await sender.SendAsync((U)new Box<object>(1)), await concrete.SendAsync((U)new B()),
                        await sender.SendAsync((Qualified)new global::Imported.@dynamic()), await concrete.SendAsync((Qualified)new Box<object>(4))];
                }
            }
            """;
        const string namespaceImport = "global using Imported;";
        const string alias = "global using @dynamic = global::System.Object;";
        string[][] imports = [[namespaceImport], ["global using static ImportedHost;"], [namespaceImport, alias]];
        foreach (var directives in imports)
        {
            var result = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource, producer, consumer, .. directives], generate: true);
            var values = await RunSdk11(result);
            Assert.Equal([1, 2, 3, 4], values);
        }

        foreach (var reference in new[] { true, false })
        {
            var contracts = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource, producer], generate: false);
            Assert.True(contracts.ExitCode == 0, contracts.Messages);
            var result = await CompileSdk11(10, [consumer, namespaceImport], generate: true,
                (reference ? contracts.Reference : contracts.Implementation, null));
            var values = await RunSdk11(result, contracts.Implementation);
            Assert.Equal([1, 2, 3, 4], values);
        }
    }

    [Theory]
    [InlineData("source")]
    [InlineData("reference")]
    [InlineData("implementation")]
    [InlineData("aliased guard")]
    [InlineData("unspellable guard")]
    public async Task Default_union_is_rejected_before_reading_value_with_shadowing_imports(string placement)
    {
        const string requests = """
            public sealed class A : IRequest<int>;
            public readonly record struct StructRequest(string Name) : IRequest<int>;
            public readonly struct ZeroStructRequest : IRequest<int>;

            [Union]
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 32)]
            public readonly struct SpoofedValue : IUnion
            {
                private readonly object? stored;
                public static int ValueReads { get; private set; }
                public object? Value
                {
                    [CompilerGenerated]
                    get
                    {
                        ValueReads++;
                        return stored ?? new StructRequest("spoofed");
                    }
                }

                [CompilerGenerated] public SpoofedValue(A value) => stored = value;
                [CompilerGenerated] public SpoofedValue(StructRequest value) => stored = value;
            }
            """;
        var name = placement.Replace(' ', '_');
        var contracts = Compilation(ClosedUnionSource(requests, ["A", "ZeroStructRequest"]), "UnionDefaultContracts_" + name);
        var input = UnionConsumer("UnionDefaultConsumer_" + name, EmitContracts(contracts, placement == "reference"), """
            c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<StructRequest>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<ZeroStructRequest>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Pipeline<StructRequest>(DispatchFamily.SendAsync, Stage.Hook<StructHook>());
            c.RequestUnion<SpoofedValue>();
            """, """
            public sealed class CaseHandler : IRequestHandler<A, int>, IRequestHandler<StructRequest, int>, IRequestHandler<ZeroStructRequest, int>
            {
                public static int Calls;
                public ValueTask<int> HandleAsync(A request, CancellationToken ct) => throw new System.InvalidOperationException();
                public ValueTask<int> HandleAsync(StructRequest request, CancellationToken ct) => new(++Calls);
                public ValueTask<int> HandleAsync(ZeroStructRequest request, CancellationToken ct) => new(++Calls);
            }

            public sealed class StructHook : ISendRequestTransform<StructRequest>
            {
                public static int Calls;
                public StructRequest Before(StructRequest request, CancellationToken ct)
                {
                    Calls++;
                    return request;
                }
            }

            public static class Dispatch
            {
                public static async Task<(System.ArgumentException?, int, int, int, int)> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    System.ArgumentException? empty = null;
                    try { _ = sender.SendAsync(default(SpoofedValue)); }
                    catch (System.ArgumentException error) { empty = error; }
                    var boxed = await sender.SendAsync(new Choice(default(ZeroStructRequest)));
                    return (empty, SpoofedValue.ValueReads, StructHook.Calls, CaseHandler.Calls, boxed);
                }
            }
            """).AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            global using @nint = System.String;

            namespace UnionRegression;

            public static class ShadowingExtensions
            {
                public static bool ContainsAnyExcept(this System.ReadOnlySpan<byte> span, byte value) =>
                    throw new System.InvalidOperationException("The union used a consumer extension method.");
            }
            """, SyncParseOptions));
        if (placement == "source")
            input = input.RemoveReferences(input.References.Last()).AddSyntaxTrees(contracts.SyntaxTrees);
        const string configuration = "Zendiator.DependencyInjection.ZendiatorConfiguration";
        if (placement.EndsWith(" guard", StringComparison.Ordinal))
        {
            input = input.AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                namespace Zendiator.Dispatch;

                public static class ZendiatorRequestUnionGuard
                {
                    public static void ThrowIfEmpty<T>(in T request) where T : struct { }
                    public static System.ArgumentException InvalidCase() => new("Local guard", "local");
                }
                """, SyncParseOptions));
            if (placement == "aliased guard")
            {
                var runtime = input.GetTypeByMetadataName(configuration)!.ContainingAssembly;
                var reference = input.References.Single(item => SymbolEqualityComparer.Default.Equals(input.GetAssemblyOrModuleSymbol(item), runtime));
                input = input.ReplaceReference(reference, reference.WithAliases(["global", "package"]));
            }
        }
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        if (placement == "unspellable guard")
        {
            Assert.Equal(2, diagnostics.Length);
            Assert.All(diagnostics, diagnostic =>
            {
                Assert.Equal("ZEN0035", diagnostic.Id);
                Assert.Contains("cannot name the Zendiator runtime request union guard unambiguously", diagnostic.GetMessage());
            });
            Assert.DoesNotContain(driver.GetRunResult().GeneratedTrees,
                tree => tree.FilePath.Contains("Zendiator.RequestUnions.", StringComparison.Ordinal));
            return;
        }
        Assert.Empty(diagnostics);

        using var consumer = new MemoryStream();
        var emitted = output.Emit(consumer);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        consumer.Position = 0;
        if (placement != "source")
        {
            using var contractStream = new MemoryStream(EmitContracts(contracts, referenceAssembly: false));
            AssemblyLoadContext.Default.LoadFromStream(contractStream);
        }
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("UnionRegression.Dispatch")!.GetMethod("Run")!;
        var (empty, reads, hooks, handlers, result) = await (Task<(ArgumentException?, int, int, int, int)>)run.Invoke(null, null)!;
        Assert.Equal((0, 0, 1, 1), (reads, hooks, handlers, result));
        Assert.Equal("request", Assert.IsType<ArgumentException>(empty).ParamName);

        var generated = driver.GetRunResult().GeneratedTrees;
        var unionTree = Assert.Single(generated, tree => tree.FilePath.Contains("Zendiator.RequestUnions.", StringComparison.Ordinal));
        var semantic = output.GetSemanticModel(unionTree);
        var guardCalls = unionTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ThrowIfEmpty" or "InvalidCase" }).ToArray();
        Assert.Equal(4, guardCalls.Length);
        var expectedAssembly = output.GetTypeByMetadataName(configuration)!.ContainingAssembly;
        Assert.All(guardCalls, call => Assert.True(SymbolEqualityComparer.Default.Equals(expectedAssembly, semantic.GetSymbolInfo(call).Symbol?.ContainingAssembly)));
        if (placement == "aliased guard")
        {
            Assert.Contains("extern alias package;", unionTree.ToString(), StringComparison.Ordinal);
            Assert.All(generated.Where(tree => tree != unionTree), tree => Assert.DoesNotContain("extern alias package;", tree.ToString(), StringComparison.Ordinal));
        }
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Request_union_matches_dynamic_and_named_tuple_cases_by_csharp_identity()
    {
        var contracts = ClosedUnionAssembly("IdentityUnionContracts", "public sealed class Box<T> : IRequest<int>;",
            "Box<dynamic>", "Box<(int Code, string Name)>");
        var input = UnionConsumer("IdentityUnionConsumer", contracts, """
            c.Handlers<Box<object>>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<Box<(int, string)>>(DispatchFamily.SendAsync, typeof(CaseHandler));
            """, """
            public sealed class CaseHandler : IRequestHandler<Box<object>, int>, IRequestHandler<Box<(int, string)>, int>
            {
                public ValueTask<int> HandleAsync(Box<object> request, CancellationToken ct) => new(1);
                public ValueTask<int> HandleAsync(Box<(int, string)> request, CancellationToken ct) => new(2);
            }
            """);
        Assert.Single(Run(input, true).Results.Single().GeneratedSources,
            file => file.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("dynamic", "dynamic", "\"first\"", "\"second\"", "reply")]
    [InlineData("Reply<(dynamic Keep, dynamic[] Items)>", "Reply<(dynamic Keep, object[] Items)>", "new((\"first\", []))", "new((\"second\", []))", "reply.Value.Keep")]
    public async Task Request_union_preserves_dynamic_where_all_cases_agree(string first, string second, string firstValue, string secondValue, string receiver)
    {
        var name = first == second ? "DynamicResult" : "NestedDynamicResult";
        var contracts = ClosedUnionAssembly(name + "Contracts", """
            public sealed record First<T>(T Value) : IRequest<T> where T : class;
            public sealed record Second<T>(T Value) : IRequest<T> where T : class;
            public sealed record Reply<T>(T Value);
            """, $"First<{first}>", $"Second<{second}>");
        var input = UnionConsumer(name + "Consumer", contracts, """
            c.Handlers(typeof(First<>), DispatchFamily.SendAsync, typeof(CaseHandler<>));
            c.Handlers(typeof(Second<>), DispatchFamily.SendAsync, typeof(CaseHandler<>));
            """, $$"""
            public sealed class CaseHandler<T> : IRequestHandler<First<T>, T>, IRequestHandler<Second<T>, T> where T : class
            {
                public ValueTask<T> HandleAsync(First<T> request, CancellationToken ct) => new(request.Value);
                public ValueTask<T> HandleAsync(Second<T> request, CancellationToken ct) => new(request.Value);
            }

            public static class Dispatch
            {
                public static async Task<(int, int)> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    var first = new First<{{first}}>({{firstValue}});
                    var second = new Second<{{second}}>({{secondValue}});
                    return (await Length(new Choice(first)), await Length(new Choice(second)));

                    async Task<int> Length(Choice request)
                    {
                        var reply = await sender.SendAsync(request);
                        return {{receiver}}.Length;
                    }
                }
            }
            """);
        Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        foreach (var type in new[] { "IZendiator", "Zendiator" })
        {
            var sender = output.GetTypeByMetadataName("UnionRegression.Generated.App." + type)!;
            var unionMethod = Assert.Single(sender.GetMembers("SendAsync").OfType<IMethodSymbol>(), method => method.Parameters[0].Type.Name == "Choice");
            var result = ((INamedTypeSymbol)unionMethod.ReturnType).TypeArguments.Single();
            Assert.Equal(second, result.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        }

        using var contractStream = new MemoryStream(contracts);
        using var consumer = new MemoryStream(EmitContracts(output, referenceAssembly: false));
        AssemblyLoadContext.Default.LoadFromStream(contractStream);
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("UnionRegression.Dispatch")!.GetMethod("Run")!;
        Assert.Equal((5, 6), await (Task<(int, int)>)run.Invoke(null, null)!);
    }

    [Theory]
    [InlineData("string?", "string", false)]
    [InlineData("string", "string?", false)]
    [InlineData("string", "string", true)]
    [InlineData("string", "string?", true)]
    public void Request_union_matches_nested_request_nullability(string caseType, string routeType, bool oblivious)
    {
        var source = ClosedUnionSource("public sealed record Box<T>(T Value) : IRequest<int>;" +
            (oblivious ? "\n#nullable disable\n" : ""), [$"Box<{caseType}>"]);
        var contracts = EmitContracts(oblivious ? source.Replace("object? Value", "object Value", StringComparison.Ordinal) : source, "NullableRequestContracts");
        var input = UnionConsumer("NullableRequestConsumer", contracts,
            $"c.Handlers<Box<{routeType}>>(DispatchFamily.SendAsync, typeof(CaseHandler));", $$"""
            public sealed class CaseHandler : IRequestHandler<Box<{{routeType}}>, int>
            {
                public ValueTask<int> HandleAsync(Box<{{routeType}}> request, CancellationToken ct) => new(request.Value?.Length ?? 0);
            }
            """);
        if (oblivious)
            input = input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Id != "ZEN0035"));
        var files = driver.GetRunResult().Results.Single().GeneratedSources;
        if (oblivious)
        {
            Assert.Empty(diagnostics);
            Assert.Single(files, file => file.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal));
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("ZEN0035", diagnostic.Id);
        Assert.Contains($"case global::UnionContracts.Box<{caseType}> needs its own typed SendAsync handler route", diagnostic.GetMessage());
        Assert.DoesNotContain(files, file => file.SourceText.ToString().Contains("UnionRegression.Generated.App", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("int?", "notnull", "open", false)]
    [InlineData("int?", "notnull", "open", true)]
    [InlineData("string?", "notnull", "open", false)]
    [InlineData("string?", "class", "open", false)]
    [InlineData("int?", "notnull", "closed-generic", false)]
    [InlineData("string?", "string", "closed", false)]
    [InlineData("string?", "string", "closed", true)]
    [InlineData("string", "string?", "closed", false)]
    public void Request_union_rejects_incompatible_handler_nullability(string argument, string contract, string registration, bool warningsAsErrors)
    {
        var contracts = ClosedUnionAssembly("HandlerNullabilityContracts", """
            public sealed record Box<T>(T Value) : IRequest<int>;
            public readonly struct B : IRequest<int>;
            """, $"Box<{argument}>", "B");
        var boxRoute = registration switch
        {
            "open" => "c.Handlers(typeof(Box<>), DispatchFamily.SendAsync, typeof(BoxHandler<>));",
            "closed-generic" => $$"""
                #nullable disable warnings
                c.Handlers<Box<{{argument}}>>(DispatchFamily.SendAsync, typeof(BoxHandler<{{argument}}>));
                #nullable enable warnings
                """,
            _ => $"c.Handlers<Box<{argument}>>(DispatchFamily.SendAsync, typeof(StringBoxHandler));"
        };
        var generic = registration != "closed";
        var boxHandler = generic
            ? $"BoxHandler<T> : IRequestHandler<Box<T>, int> where T : {contract}"
            : $"StringBoxHandler : IRequestHandler<Box<{contract}>, int>";
        var input = UnionConsumer("HandlerNullabilityConsumer", contracts, $$"""
            {{boxRoute}}
            c.Handlers<B>(DispatchFamily.SendAsync, typeof(SiblingHandler));
            """, $$"""
            public sealed class {{boxHandler}}
            {
                public ValueTask<int> HandleAsync(Box<{{(generic ? "T" : contract)}}> request, CancellationToken ct) =>
                    throw new System.InvalidOperationException();
            }

            [Handler]
            public sealed class SiblingHandler : IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(1);
            }

            [ZendiatorComposition("sibling")]
            public sealed class Sibling;

            public static class SiblingRegistration
            {
                public static void Register(IServiceCollection services) => services.AddZendiator<Sibling>(c =>
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(SiblingHandler)));
            }
            """);
        input = input.WithOptions(input.Options.WithGeneralDiagnosticOption(warningsAsErrors ? ReportDiagnostic.Error : ReportDiagnostic.Default));
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);

        var rejection = Assert.Single(diagnostics);
        Assert.Equal("ZEN0035", rejection.Id);
        Assert.Contains($"case global::UnionContracts.Box<{argument}> ", rejection.GetMessage());
        Assert.Equal("c.RequestUnion<Choice>()", rejection.Location.SourceTree!.GetText().ToString(rejection.Location.SourceSpan));
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Id != "ZEN0035"));
        Assert.DoesNotContain(driver.GetRunResult().Results.Single().GeneratedSources,
            file => file.SourceText.ToString().Contains("UnionRegression.Generated.App", StringComparison.Ordinal));
        Assert.NotNull(output.GetTypeByMetadataName("UnionRegression.Generated.Sibling.IZendiator"));
        Assert.NotNull(output.GetTypeByMetadataName("UnionRegression.Generated.Sibling.Zendiator"));
        Assert.NotNull(output.GetTypeByMetadataName("UnionRegression.Generated.Sibling.ZendiatorGeneratedRegistrar"));
    }

    [Theory]
    [InlineData("notnull", false, "T", "int", "42", "string", "\"valid\"")]
    [InlineData("class?", false, "T", "string?", "null", "object", "new object()")]
    [InlineData("class", true, "T", "string?", "null", "object", "new object()")]
    [InlineData("class", false, "T?", "string?", "null", "object?", "null")]
    public async Task Request_union_dispatches_valid_generic_handler_arguments_once(string constraint, bool oblivious, string requestArgument,
        string first, string firstValue, string second, string secondValue)
    {
        var suffix = constraint.TrimEnd('?') + firstValue.Length + oblivious + requestArgument.TrimEnd('?') + second.Length;
        var contracts = ClosedUnionAssembly("ConstrainedUnionContracts" + suffix,
            "public sealed record Box<T>(int Number, T Value) : IRequest<int>;", $"Box<{first}>", $"Box<{second}>");
        var input = UnionConsumer("ConstrainedUnionConsumer" + suffix, contracts, """
            c.Handlers(typeof(Box<>), DispatchFamily.SendAsync, typeof(CaseHandler<>));
            c.Pipeline(typeof(Box<>), DispatchFamily.SendAsync, Stage.Wrapper(typeof(Wrapper<>)));
            """, $$"""
            #nullable {{(oblivious ? "disable" : "enable")}}
            public sealed class CaseHandler<T> : IRequestHandler<Box<{{requestArgument}}>, int> where T : {{constraint}}
            {
                public static int Calls;
                public ValueTask<int> HandleAsync(Box<{{requestArgument}}> request, CancellationToken ct)
                {
                    Calls++;
                    return new(request.Number);
                }
            }

            public sealed class Wrapper<T> : IAsyncSendWrapper<Box<{{requestArgument}}>, int> where T : {{constraint}}
            {
                public static int Calls;
                public ValueTask<int> InvokeAsync<TNext>(Box<{{requestArgument}}> request, TNext next, CancellationToken ct)
                    where TNext : IAsyncSendContinuation<Box<{{requestArgument}}>, int>
                {
                    Calls++;
                    return next.InvokeAsync(request, ct);
                }
            }
            #nullable enable

            public static class Dispatch
            {
                public static async Task<(int, int, int, int, int, int)> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    var first = await sender.SendAsync(new Choice(new Box<{{first}}>(11, {{firstValue}})));
                    var second = await sender.SendAsync(new Choice(new Box<{{second}}>(22, {{secondValue}})));
                    return (first, second, CaseHandler<{{first.TrimEnd('?')}}>.Calls, CaseHandler<{{second.TrimEnd('?')}}>.Calls,
                        Wrapper<{{first.TrimEnd('?')}}>.Calls, Wrapper<{{second.TrimEnd('?')}}>.Calls);
                }
            }
            """);
        Assert.Equal((11, 22, 1, 1, 1, 1), await RunUnionHandlerTest<(int, int, int, int, int, int)>(input, contracts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Request_union_dispatches_an_oblivious_handler_for_a_nullable_case(bool obliviousRegistration)
    {
        var contracts = ClosedUnionAssembly("ObliviousHandlerContracts" + obliviousRegistration,
            "public sealed record Box<T>(T Value) : IRequest<int>;", "Box<string?>");
        var registration = obliviousRegistration ? """
            #nullable disable
            c.Handlers<Box<string>>(DispatchFamily.SendAsync, typeof(CaseHandler));
            #nullable enable
            """ : "c.Handlers<Box<string?>>(DispatchFamily.SendAsync, typeof(CaseHandler));";
        var input = UnionConsumer("ObliviousHandlerConsumer" + obliviousRegistration, contracts, registration, """
            #nullable disable
            public sealed class CaseHandler : IRequestHandler<Box<string>, int>
            {
                public static int Calls;
                public ValueTask<int> HandleAsync(Box<string> request, CancellationToken ct)
                {
                    Calls++;
                    return new(request.Value?.Length ?? 42);
                }
            }
            #nullable enable

            public static class Dispatch
            {
                public static async Task<(int, int)> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    var result = await sender.SendAsync(new Choice(new Box<string?>(null)));
                    return (result, CaseHandler.Calls);
                }
            }
            """);
        Assert.Equal((42, 1), await RunUnionHandlerTest<(int, int)>(input, contracts));
    }

    private static async Task<T> RunUnionHandlerTest<T>(CSharpCompilation input, byte[] contracts)
    {
        Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        return await RunCompiledUnion<T>(output, contracts);
    }

    private static async Task<T> RunCompiledUnion<T>(Compilation output, byte[]? contracts = null)
    {
        if (contracts != null)
        {
            using var contractStream = new MemoryStream(contracts);
            AssemblyLoadContext.Default.LoadFromStream(contractStream);
        }
        using var consumer = new MemoryStream(EmitContracts(output, referenceAssembly: false));
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("UnionRegression.Dispatch")!.GetMethod("Run")!;
        return await (Task<T>)run.Invoke(null, null)!;
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Request_union_dispatches_tuple_results_with_different_element_names(bool reverse, bool unanimousCount)
    {
        var suffix = $"{reverse}{unanimousCount}";
        var lastName = unanimousCount ? " Count" : "";
        var contracts = ClosedUnionAssembly("TupleResultContracts" + suffix, $$"""
            public sealed class A : IRequest<(string Name, int Count)>;
            public readonly struct B : IRequest<(string Title, int Count)>;
            public sealed class C : IRequest<(string, int{{lastName}})>;
            """, reverse ? ["C", "A", "B"] : ["A", "B", "C"]);
        var count = unanimousCount ? "Count" : "Item2";
        var input = UnionConsumer("TupleResultConsumer" + suffix, contracts, """
            c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<C>(DispatchFamily.SendAsync, typeof(CaseHandler));
            """, $$"""
            public sealed class CaseHandler : IRequestHandler<A, (string First, int Count)>,
                IRequestHandler<B, (string Title, int Count)>, IRequestHandler<C, (string, int{{lastName}})>
            {
                public ValueTask<(string First, int Count)> HandleAsync(A request, CancellationToken ct) => new(("a", 1));
                public ValueTask<(string Title, int Count)> HandleAsync(B request, CancellationToken ct) => new(("b", 2));
                public ValueTask<(string, int{{lastName}})> HandleAsync(C request, CancellationToken ct) => new(("c", 3));
            }

            public static class Dispatch
            {
                public static async Task<(string, int)[]> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    var concrete = (Generated.App.Zendiator)sender;
                    var first = await sender.SendAsync(new Choice(new A()));
                    var second = await concrete.SendAsync(new Choice(new B()));
                    var third = await sender.SendAsync(new Choice(new C()));
                    return [(first.Item1, first.{{count}}), (second.Item1, second.{{count}}), (third.Item1, third.{{count}})];
                }
            }
            """);
        Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        var sender = output.GetTypeByMetadataName("UnionRegression.Generated.App.IZendiator")!;
        var unionMethod = Assert.Single(sender.GetMembers("SendAsync").OfType<IMethodSymbol>(), method => method.Parameters[0].Type.Name == "Choice");
        var result = ((INamedTypeSymbol)unionMethod.ReturnType).TypeArguments.Single();
        Assert.Equal($"(string, int{lastName})", result.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));

        using var contractStream = new MemoryStream(contracts);
        using var consumer = new MemoryStream(EmitContracts(output, referenceAssembly: false));
        AssemblyLoadContext.Default.LoadFromStream(contractStream);
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("UnionRegression.Dispatch")!.GetMethod("Run")!;
        Assert.Equal([("a", 1), ("b", 2), ("c", 3)], await (Task<(string, int)[]>)run.Invoke(null, null)!);
    }

    [Theory]
    [InlineData("Empty", "System.ValueTuple", "default")]
    [InlineData("Single", "System.ValueTuple<int>", "new(number)")]
    [InlineData("NestedTuple", "(System.ValueTuple<int> Value, int Count)", "(new(number), number)")]
    [InlineData("Generic", "Reply<System.ValueTuple<int>>", "new(new(number))")]
    [InlineData("Array", "System.ValueTuple<int>[]", "[new(number)]")]
    [InlineData("Long", "System.ValueTuple<int, int, int, int, int, int, int, System.ValueTuple<int, System.ValueTuple<int>>>",
        "(1, 2, 3, 4, 5, 6, 7, number, new(number))")]
    public async Task Request_union_dispatches_value_tuple_results(string name, string result, string value)
    {
        var contracts = ClosedUnionAssembly(name + "ValueTupleContracts", $$"""
            public sealed record Reply<T>(T Value);
            public sealed record A({{result}} Value) : IRequest<{{result}}>;
            public readonly record struct B({{result}} Value) : IRequest<{{result}}>;
            """, "A", "B");
        var input = UnionConsumer(name + "ValueTupleConsumer", contracts, handlers: $$"""
            public sealed class CaseHandler : IRequestHandler<A, {{result}}>, IRequestHandler<B, {{result}}>
            {
                public static int FirstCalls { get; private set; }
                public static int SecondCalls { get; private set; }

                public ValueTask<{{result}}> HandleAsync(A request, CancellationToken ct)
                {
                    FirstCalls++;
                    return new(request.Value);
                }

                public ValueTask<{{result}}> HandleAsync(B request, CancellationToken ct)
                {
                    SecondCalls++;
                    return new(request.Value);
                }
            }

            public static class Dispatch
            {
                public static async Task<(bool, bool, int, int)> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    var concrete = (Generated.App.Zendiator)sender;
                    var first = Create(1);
                    var second = Create(2);
                    return (Equals(first, await sender.SendAsync(new Choice(new A(first)))),
                        Equals(second, await concrete.SendAsync(new Choice(new B(second)))),
                        CaseHandler.FirstCalls, CaseHandler.SecondCalls);

                    static {{result}} Create(int number) => {{value}};
                }
            }
            """);
        input = input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
        Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));

        using var contractStream = new MemoryStream(contracts);
        using var consumer = new MemoryStream(EmitContracts(output, referenceAssembly: false));
        AssemblyLoadContext.Default.LoadFromStream(contractStream);
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("UnionRegression.Dispatch")!.GetMethod("Run")!;
        Assert.Equal((true, true, 1, 1), await (Task<(bool, bool, int, int)>)run.Invoke(null, null)!);
    }

    [Theory]
    [InlineData("[]?[]", "new string[]?[1]")]
    [InlineData("[][]?", "new string[1][]")]
    [InlineData("[]?[]?", "new string[]?[1]")]
    [InlineData("[,][]?", "new string[1, 1][]")]
    [InlineData("[]?[,]", "new string[]?[1, 1]")]
    public async Task Request_union_and_ordinary_routes_preserve_array_layers(string shape, string array)
    {
        foreach (var context in new[] { "disable", "enable" })
        {
            await VerifyArrayResult("T" + shape, "string" + shape, array, context);
            await VerifyArrayResult(Wrap("T" + shape), Wrap("string" + shape), $"new(({array}, new({array})))", context);
        }

        static string Wrap(string type) => $"Reply<({type} Items, System.ValueTuple<{type}> Single)>";
    }

    private static async Task VerifyArrayResult(string result, string closed, string value, string context)
    {
        var name = "ArrayResult" + Guid.NewGuid().ToString("N");
        var contracts = ClosedUnionAssembly(name + "Contracts", $$"""
            public sealed record Reply<T>(T Value);
            public sealed record A<T>({{result}} Value) : IRequest<{{result}}>;
            public readonly record struct B<T>({{result}} Value) : IRequest<{{result}}>;
            public sealed record C<T>({{result}} Value) : IRequest<{{result}}>;
            public sealed record First : IRequest<int>;
            public readonly record struct Second : IRequest<int>;

            [Union]
            public readonly struct UnrelatedChoice : IUnion
            {
                public object? Value { get; }
                [CompilerGenerated] public UnrelatedChoice(First value) => Value = value;
                [CompilerGenerated] public UnrelatedChoice(Second value) => Value = value;
            }
            """, "A<string>", "B<string>");
        var input = UnionConsumer(name + "Consumer", contracts, $$"""
            #nullable {{context}} annotations
            c.Handlers<A<string>>(DispatchFamily.SendAsync, typeof(CaseHandler<string>));
            c.Handlers<B<string>>(DispatchFamily.SendAsync, typeof(CaseHandler<string>));
            c.Handlers<C<string>>(DispatchFamily.SendAsync, typeof(CaseHandler<string>));
            """, $$"""
            #nullable enable annotations
            public sealed class CaseHandler<T> : IRequestHandler<A<T>, {{result}}>, IRequestHandler<B<T>, {{result}}>, IRequestHandler<C<T>, {{result}}>
            {
                public ValueTask<{{result}}> HandleAsync(A<T> request, CancellationToken ct) => new(request.Value);
                public ValueTask<{{result}}> HandleAsync(B<T> request, CancellationToken ct) => new(request.Value);
                public ValueTask<{{result}}> HandleAsync(C<T> request, CancellationToken ct) => new(request.Value);
            }

            [Handler]
            public sealed class UnrelatedHandler : IRequestHandler<First, int>, IRequestHandler<Second, int>
            {
                public ValueTask<int> HandleAsync(First request, CancellationToken ct) => new(1);
                public ValueTask<int> HandleAsync(Second request, CancellationToken ct) => new(2);
            }

            [ZendiatorComposition("unrelated")]
            public sealed class Unrelated;

            public static class Dispatch
            {
                public static async Task<bool> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    RegisterUnrelated(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    var concrete = (Generated.App.Zendiator)sender;
                    var unrelated = scope.ServiceProvider.GetRequiredService<Generated.Unrelated.IZendiator>();
                    var first = Create();
                    var second = Create();
                    return ReferenceEquals(first, await sender.SendAsync(new Choice(new A<string>(first))))
                        && ReferenceEquals(second, await concrete.SendAsync(new Choice(new B<string>(second))))
                        && ReferenceEquals(first, await sender.SendAsync(new C<string>(first)))
                        && ReferenceEquals(second, await unrelated.SendAsync(new C<string>(second)));

                    static {{closed}} Create() => {{value}};
                }

                private static void RegisterUnrelated(IServiceCollection services) => services.AddZendiator<Unrelated>(c =>
                {
                    #nullable {{context}} annotations
                    c.Handlers<C<string>>(DispatchFamily.SendAsync, typeof(CaseHandler<string>));
                    #nullable enable annotations
                    c.Handlers<First>(DispatchFamily.SendAsync, typeof(UnrelatedHandler));
                    c.Handlers<Second>(DispatchFamily.SendAsync, typeof(UnrelatedHandler));
                    c.RequestUnion<UnrelatedChoice>();
                });
            }
            """);
        input = input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
        Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));

        var originalTree = input.SyntaxTrees.Single();
        var original = output.GetSemanticModel(originalTree);
        var handlerSyntax = originalTree.GetRoot().DescendantNodes().OfType<TypeOfExpressionSyntax>().First();
        var handler = (INamedTypeSymbol)original.GetTypeInfo(handlerSyntax.Type).Type!;
        var expected = handler.AllInterfaces.First(contract => contract.Name == "IRequestHandler").TypeArguments[1];
        foreach (var receiver in new[] { "IZendiator", "Zendiator" })
        {
            AssertRoutes("App", receiver, "A", "B", "Choice", "C");
            AssertRoutes("Unrelated", receiver, "C");
        }

        using var contractStream = new MemoryStream(contracts);
        using var consumer = new MemoryStream(EmitContracts(output, referenceAssembly: false));
        AssemblyLoadContext.Default.LoadFromStream(contractStream);
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("UnionRegression.Dispatch")!.GetMethod("Run")!;
        Assert.True(await (Task<bool>)run.Invoke(null, null)!);

        void AssertRoutes(string composition, string receiver, params string[] cases)
        {
            var sender = output.GetTypeByMetadataName($"UnionRegression.Generated.{composition}.{receiver}")!;
            foreach (var request in cases)
            {
                var overload = Assert.Single(sender.GetMembers("SendAsync").OfType<IMethodSymbol>(), method => method.Parameters[0].Type.Name == request);
                var syntax = (MethodDeclarationSyntax)overload.DeclaringSyntaxReferences.Single().GetSyntax();
                var bound = output.GetSemanticModel(syntax.SyntaxTree).GetDeclaredSymbol(syntax)!;
                AssertTypeAnnotations(expected, ((INamedTypeSymbol)bound.ReturnType).TypeArguments.Single());
            }
        }
    }

    [Theory]
    [InlineData("Outer<string?>.Inner")]
    [InlineData("Outer<string>.Inner")]
    [InlineData("List<Outer<string?>.Inner>")]
    [InlineData("Outer<string?>.Inner[]")]
    [InlineData("(Outer<string?>.Inner, string?)")]
    [InlineData("List<(Outer<string?>.Inner~[][]?, Outer<List<string?~>>.Nested<string?~>)>?")]
    [InlineData("~string")]
    [InlineData("string?")]
    public void Request_union_and_typed_routes_preserve_mixed_nullable_annotations(string shape)
    {
        var result = shape.Replace(".Inner", "." + Oblivious("Inner"), StringComparison.Ordinal)
            .Replace("~>", Oblivious(">"), StringComparison.Ordinal)
            .Replace("~[]", Oblivious("[]"), StringComparison.Ordinal)
            .Replace("~string", Oblivious("string"), StringComparison.Ordinal)
            .Replace("List<", "global::System.Collections.Generic.List<", StringComparison.Ordinal);
        var contracts = ClosedUnionAssembly("MixedNullableContracts", $$"""
            public class Outer<T>
            {
                public class Inner;
                public class Nested<U>;
            }
            public sealed class A : IRequest<{{result}}>;
            public readonly struct B : IRequest<{{result}}>;
            """, "A", "B");
        foreach (var registerUnion in new[] { false, true })
        {
            var unionCall = registerUnion
                ? $"public static ValueTask<{result}> Union(Generated.App.IZendiator sender, Choice request) => sender.SendAsync(request);"
                : "";
            var input = UnionConsumer("MixedNullableConsumer", contracts, handlers: $$"""
                public sealed class CaseHandler : IRequestHandler<A, {{result}}>, IRequestHandler<B, {{result}}>
                {
                    public ValueTask<{{result}}> HandleAsync(A request, CancellationToken ct) => default;
                    public ValueTask<{{result}}> HandleAsync(B request, CancellationToken ct) => default;
                }

                public static class Calls
                {
                    public static ValueTask<{{result}}> Ordinary(Generated.App.IZendiator sender) => sender.SendAsync(new A());
                    {{unionCall}}
                }
                """);
            if (!registerUnion)
            {
                var tree = input.SyntaxTrees.Single();
                input = input.ReplaceSyntaxTree(tree,
                    CSharpSyntaxTree.ParseText(tree.ToString().Replace("c.RequestUnion<Choice>();", "", StringComparison.Ordinal), SyncParseOptions));
            }
            input = input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));
            var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            Assert.Empty(diagnostics);
            Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
            if (!registerUnion)
                continue;

            var expected = output.GetTypeByMetadataName("UnionContracts.A")!.AllInterfaces.Single().TypeArguments.Single();
            foreach (var receiver in new[] { "IZendiator", "Zendiator" })
            {
                var overloads = output.GetTypeByMetadataName("UnionRegression.Generated.App." + receiver)!.GetMembers("SendAsync");
                Assert.Equal(3, overloads.Length);
                foreach (var method in overloads.OfType<IMethodSymbol>())
                    AssertTypeAnnotations(expected, ((INamedTypeSymbol)method.ReturnType).TypeArguments.Single());
            }
            Assert.Contains(driver.GetRunResult().Results.Single().GeneratedSources,
                file => file.HintName.StartsWith("Zendiator.Dispatch.", StringComparison.Ordinal));
        }

        static string Oblivious(string token) => "\n#nullable disable annotations\n" + token + "\n#nullable enable annotations\n";
    }

    [Net11CompilerTheory]
    [InlineData("Choice<string>", "Choice<string?>", true, false, true)]
    [InlineData("Choice<string>", "Choice<string?>", false, true, false)]
    [InlineData("Choice<string?>", "Choice<string>", false, true, false)]
    [InlineData("Choice<string[]>", "Choice<string?[]?>", true, false, true)]
    [InlineData("Outer<string>.Choice<string>", "Outer<string?>.Choice<string?>", true, false, true)]
    [InlineData("Choice<Outer<string?>.Inner>", "Choice<Outer<string?>.Inner?>", false, true, true)]
    public async Task Request_union_preserves_registered_annotations_in_all_facades(string registered, string alternative,
        bool obliviousArgument, bool obliviousReturn, bool acceptsAlternative)
    {
        var registration = registered.Replace(".Inner", "." + DisableAnnotations("Inner"), StringComparison.Ordinal);
        if (obliviousArgument)
            registration = DisableAnnotations(registration);
        var result = obliviousReturn ? "string" : "string?";
        var returnType = obliviousReturn ? DisableAnnotations("ValueTask<string>") : "ValueTask<string?>";
        var contracts = $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Zendiator;
            namespace Shapes;

            public union Choice<T>(A, B);
            public class Outer<T>
            {
                public class Inner;
                public union Choice<U>(A, B);
            }

            {{(obliviousReturn ? "#nullable disable annotations" : "")}}
            public sealed class A : IRequest<{{result}}>;
            public readonly struct B : IRequest<{{result}}>;
            [Handler]
            public sealed class Handler : IRequestHandler<A, {{result}}>, IRequestHandler<B, {{result}}>
            {
                public ValueTask<{{result}}> HandleAsync(A request, CancellationToken token) => new("a");
                public ValueTask<{{result}}> HandleAsync(B request, CancellationToken token) => new("b");
            }
            #nullable enable annotations

            public interface IExpected
            {
                {{returnType}} SendAsync({{registration}} request, CancellationToken cancellationToken = default);
            }
            """;
        var facade = $$"""
            using Microsoft.Extensions.DependencyInjection;
            using Shapes;
            using Zendiator;
            using Zendiator.DependencyInjection;
            using Zendiator.Generated.App;
            [ZendiatorComposition("annotations")] public sealed class App;
            public static class Facade
            {
                public static void Register(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(Shapes.Handler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Shapes.Handler));
                    c.RequestUnion<{{registration}}>();
                });

                public static void Send(IZendiator sender, global::Zendiator.Generated.App.Zendiator concrete)
                {
                    _ = sender.SendAsync(new {{registered}}(new A()));
                    _ = concrete.SendAsync(new {{registered}}(new B()));
                    {{(acceptsAlternative ? Calls(alternative) : "")}}
                }
            }
            """;
        var downstream = $$"""
            using Shapes;
            using Zendiator.Generated.App;
            public static class Downstream
            {
                public static void Send(IZendiator sender, global::Zendiator.Generated.App.Zendiator concrete)
                {
                    {{Calls(registered)}}
                    {{Calls(alternative)}}
                }
            }
            """;
        var producer = await CompileSdk11(11, [contracts], generate: false);
        AssertSdk11Diagnostics(producer, []);
        foreach (var image in new byte[]?[] { null, producer.Reference, producer.Implementation })
        {
            (byte[] Image, string? Alias)[] references = image == null ? [] : [(image, null)];
            var output = await CompileSdk11(11, image == null ? [contracts, facade] : [facade], generate: true, references);
            AssertSdk11Diagnostics(output, []);

            var inspection = CSharpCompilation.Create("Inspect", references:
                [.. TargetFrameworkReferences(FindTargetingPack(11)!), MetadataReference.CreateFromImage(output.Implementation),
                    .. references.Select(reference => MetadataReference.CreateFromImage(reference.Image))],
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
            var expected = Assert.Single(inspection.GetTypeByMetadataName("Shapes.IExpected")!.GetMembers("SendAsync").OfType<IMethodSymbol>());
            var ns = inspection.GlobalNamespace.GetNamespaceMembers().Single(n => n.Name == "Zendiator")
                .GetNamespaceMembers().Single(n => n.Name == "Generated")
                .GetNamespaceMembers().Single(n => n.Name == "Interceptors");
            var interceptors = ns.GetTypeMembers().SelectMany(type => type.GetMembers("Intercept").OfType<IMethodSymbol>())
                .Where(method => method.Parameters.Length == 3 &&
                    SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, expected.Parameters[0].Type)).ToArray();
            foreach (var receiver in new[] { "IZendiator", "Zendiator" })
            {
                var type = inspection.GetTypeByMetadataName("Zendiator.Generated.App." + receiver)!;
                var method = Assert.Single(type.GetMembers("SendAsync").OfType<IMethodSymbol>(), IsUnionOverload);
                AssertSignature(method, 0, expected);
                var receiverInterceptors = interceptors.Where(interceptor => SymbolEqualityComparer.Default.Equals(interceptor.Parameters[0].Type, type)).ToArray();
                Assert.Equal(acceptsAlternative ? 2 : 1, receiverInterceptors.Length);
                foreach (var interceptor in receiverInterceptors)
                {
                    Assert.Equal(NullableAnnotation.NotAnnotated, interceptor.Parameters[0].NullableAnnotation);
                    AssertSignature(interceptor, 1, expected);
                }
            }

            foreach (var facadeImage in new[] { output.Reference, output.Implementation })
            {
                var caller = await CompileSdk11(11, [downstream], generate: false, [.. references, (facadeImage, null)]);
                AssertSdk11Diagnostics(caller, acceptsAlternative ? [] : ["CS8620", "CS8620"]);
            }

            bool IsUnionOverload(IMethodSymbol method) =>
                SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, expected.Parameters[0].Type);
        }

        static string Calls(string type) => $$"""
            _ = sender.SendAsync(new {{type}}(new A()));
            _ = concrete.SendAsync(new {{type}}(new B()));
            """;

        static void AssertSignature(IMethodSymbol method, int start, IMethodSymbol expected)
        {
            AssertTypeAnnotations(expected.ReturnType, method.ReturnType);
            foreach (var (formal, actual) in expected.Parameters.Zip(method.Parameters.Skip(start)))
                AssertTypeAnnotations(formal.Type, actual.Type);
        }
    }

    private static string DisableAnnotations(string type) =>
        "\n#nullable disable annotations\n" + type + "\n#nullable enable annotations\n";

    private const string UnionCompositionImports = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.Extensions.DependencyInjection;
        using Zendiator;
        using Zendiator.DependencyInjection;

        """;

    private const string GuardedUnionCases = """
        public sealed class A : IRequest<int>;
        public readonly struct B : IRequest<int>;

        [Handler]
        public sealed class CaseHandler : IRequestHandler<A, int>, IRequestHandler<B, int>
        {
            public static int ACount, BCount;
            public ValueTask<int> HandleAsync(A request, CancellationToken token) { ACount++; return new(11); }
            public ValueTask<int> HandleAsync(B request, CancellationToken token) { BCount++; return new(22); }
        }
        """;

    [Net11CompilerFact]
    public async Task Request_union_forwards_to_nullable_public_routes_from_source_and_metadata()
    {
        const string contracts = UnionCompositionImports + GuardedUnionCases + """

            public union Choice(A, B);
            public interface IExpected
            {
                ValueTask<int> SendAsync(A? request, CancellationToken cancellationToken = default);
            }
            """;
        const string consumer = UnionCompositionImports + """
            using Zendiator.Generated.App;
            using Concrete = Zendiator.Generated.App.Zendiator;

            [ZendiatorComposition("guarded")] public sealed class App;
            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    var services = new ServiceCollection();
                    services.AddZendiator<App>(c =>
                    {
                        c.Handlers<A?>(DispatchFamily.SendAsync, typeof(CaseHandler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
                        c.RequestUnion<Choice>();
                    });
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<IZendiator>();
                    var concrete = (Concrete)sender;
                    CaseHandler.ACount = CaseHandler.BCount = 0;
                    int guards = 0;
                    try { await sender.SendAsync((A?)null); }
                    catch (ArgumentNullException error) when (error.ParamName == "request") { guards++; }
                    try { await concrete.SendAsync(default(Choice)); }
                    catch (ArgumentException error) when (error.ParamName == "request") { guards++; }
                    if (CaseHandler.ACount != 0 || CaseHandler.BCount != 0)
                        throw new InvalidOperationException("A guard reached a handler.");

                    return [await sender.SendAsync(new A()), await sender.SendAsync(new Choice(new B())),
                        await concrete.SendAsync(new Choice(new A())), await concrete.SendAsync(new A()),
                        CaseHandler.ACount, CaseHandler.BCount, guards, await SendAlternate(new Alternate())];
                }

                private static ValueTask<int> SendAlternate(IZendiator alternate) => alternate.SendAsync(new Choice(new A()));
            }

            public sealed class Alternate : IZendiator
            {
                public ValueTask<int> SendAsync(A? request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
                public ValueTask<int> SendAsync(B request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
                public ValueTask<int> SendAsync(Choice request, CancellationToken cancellationToken = default) => new(99);
            }
            """;

        string[] sources = [UnionMarkerSource, UnionInterfaceSource, contracts];
        var producer = await CompileSdk11(10, sources, generate: false);
        AssertSdk11Diagnostics(producer, []);
        foreach (var image in new byte[]?[] { null, producer.Reference, producer.Implementation })
        {
            (byte[] Image, string? Alias)[] references = image == null ? [] : [(image, null)];
            var output = await CompileSdk11(10, image == null ? [.. sources, consumer] : [consumer], generate: true, references);
            AssertSdk11Diagnostics(output, []);
            var inspection = CSharpCompilation.Create("InspectGuardedRoutes", references:
                [.. TargetFrameworkReferences(FindTargetingPack(10)!), MetadataReference.CreateFromImage(output.Implementation),
                    .. references.Select(reference => MetadataReference.CreateFromImage(reference.Image))],
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
            var expected = Assert.Single(inspection.GetTypeByMetadataName("IExpected")!.GetMembers("SendAsync").OfType<IMethodSymbol>()).Parameters[0].Type;
            Assert.Equal(NullableAnnotation.Annotated, expected.NullableAnnotation);
            foreach (var receiver in new[] { "IZendiator", "Zendiator" })
            {
                var type = inspection.GetTypeByMetadataName("Zendiator.Generated.App." + receiver)!;
                var method = Assert.Single(type.GetMembers("SendAsync").OfType<IMethodSymbol>(),
                    candidate => SymbolEqualityComparer.Default.Equals(candidate.Parameters[0].Type, expected));
                AssertTypeAnnotations(expected, method.Parameters[0].Type);
            }
            Assert.Equal(2, output.Generated.Count(source =>
                source.Contains("Intercept(this global::Zendiator.Generated.App.IZendiator mediator, global::Choice p0", StringComparison.Ordinal)));
            var values = await RunSdk11(output, image == producer.Reference ? [producer.Implementation] : []);
            Assert.Equal([11, 22, 11, 11, 3, 1, 2, 99], values);
        }
    }

    [Net11CompilerTheory]
    [InlineData("Choice<string>", "Choice<string?>", false, true)]
    [InlineData("Choice<string?>", "Choice<string>", false, true)]
    [InlineData("Choice<string>", "Choice<string?>", true, true)]
    [InlineData("Choice<string?>", "Choice<string>", true, true)]
    [InlineData("Choice", "Choice", false, true)]
    [InlineData("Choice<object>", "Choice<dynamic>", false, true)]
    [InlineData("Choice<dynamic>", "Choice<object>", true, true)]
    [InlineData("Choice<(string First, int Second)>", "Choice<(string Name, int Count)>", false, true)]
    [InlineData("Choice<System.ValueTuple<string, int>>", "Choice<(string Name, int Count)>", true, true)]
    [InlineData("Choice<string[]>", "Choice<string?[]?>", false, true)]
    [InlineData("Choice<string?[]?>", "Choice<string[]>", true, true)]
    [InlineData("Outer<string>.Inner<string?>", "Outer<string?>.Inner<string>", false, true)]
    [InlineData("Choice<int>", "Choice<int?>", false, false)]
    [InlineData("Choice<int?>", "Choice<int>", true, false)]
    [InlineData("Choice<string[]>", "Choice<string[,]>", false, false)]
    public async Task Request_union_checks_closed_overload_signature_identity(string route, string union, bool typeOf, bool collision)
    {
        var registered = typeOf ? $"Handlers(typeof({route})," : $"Handlers<{route}>(";
        var handlerRequest = route == "Choice<dynamic>" ? "Choice<object>" : route;
        var source = UnionCompositionImports + GuardedUnionCases + $$"""

            public union Choice(A, B) : IRequest<int>;
            public union Choice<T>(A, B) : IRequest<int>;
            public class Outer<T>
            {
                public union Inner<U>(A, B) : IRequest<int>;
            }

            [Handler]
            public sealed class OwnHandler : IRequestHandler<{{handlerRequest}}, int>
            {
                public ValueTask<int> HandleAsync({{handlerRequest}} request, CancellationToken token) => new(33);
            }
            [ZendiatorComposition("collision")] public sealed class App;
            [ZendiatorComposition("sibling")] public sealed class Sibling;
            public static class Registration
            {
                public static void Register(IServiceCollection services)
                {
                    services.AddZendiator<App>(c =>
                    {
                        c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
                        c.{{registered}} DispatchFamily.SendAsync, typeof(OwnHandler));
                        c.RequestUnion<{{union}}>();
                    });
                    services.AddZendiator<Sibling>(c => c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler)));
                }
            }
            """;
        var output = await CompileSdk11(11, [source], generate: true);
        if (collision)
        {
            AssertSdk11Diagnostics(output, [], "already has a typed SendAsync route of its own");
            var prefix = source[..source.IndexOf("c.RequestUnion<", StringComparison.Ordinal)];
            Assert.Contains($"Source0.cs({prefix.Count(c => c == '\n') + 1},{prefix.Length - prefix.LastIndexOf('\n')}): error ZEN0035", output.Messages);
            Assert.DoesNotContain(output.Generated, file => file.Contains("namespace Zendiator.Generated.App", StringComparison.Ordinal));
        }
        else
        {
            AssertSdk11Diagnostics(output, []);
            var inspection = CSharpCompilation.Create("InspectCoexistingRoutes", references:
                [.. TargetFrameworkReferences(FindTargetingPack(11)!), MetadataReference.CreateFromImage(output.Implementation)]);
            foreach (var receiver in new[] { "IZendiator", "Zendiator" })
            {
                var methods = inspection.GetTypeByMetadataName("Zendiator.Generated.App." + receiver)!.GetMembers("SendAsync").OfType<IMethodSymbol>();
                Assert.Equal(2, methods.Count(method => method.Parameters[0].Type.Name == "Choice"));
            }
        }
        Assert.Contains(output.Generated, file => file.Contains("namespace Zendiator.Generated.Sibling", StringComparison.Ordinal) &&
            file.Contains("interface IZendiator", StringComparison.Ordinal));
    }

    [Net11CompilerTheory]
    [InlineData("A?", "Choice", "case global::A? must be a public nonnullable request class or struct")]
    [InlineData("S?", "Choice", "case global::S? must be a public nonnullable request class or struct")]
    [InlineData("A", "Choice?", "must be a C# named union with declared cases")]
    public async Task Request_union_rejects_nullable_case_declarations_and_nullable_union_registration(string caseType, string union, string message)
    {
        var source = UnionCompositionImports + GuardedUnionCases + $$"""

            public readonly struct S : IRequest<int>;
            public union Choice({{caseType}}, B);
            [ZendiatorComposition("bad-case")] public sealed class App;
            public static class Registration
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<A?>(DispatchFamily.SendAsync, typeof(CaseHandler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
                    c.RequestUnion<{{union}}>();
                });
            }
            """;
        var output = await CompileSdk11(11, [source], generate: true);
        AssertSdk11Diagnostics(output, [], message);
        Assert.Contains("error ZEN0035:", output.Messages);
    }

    [Net11CompilerTheory]
    [InlineData("A?", "A", "sync-before", false)]
    [InlineData("A", "A?", "sync-before", true)]
    [InlineData("A?", "A?", "async-before", false)]
    [InlineData("A", "A?", "sync-all", true)]
    [InlineData("A?", "A?", "async-all", true)]
    [InlineData("A", "A?", "factory", true)]
    [InlineData("A?", "A", "factory", false)]
    [InlineData("A", "A?", "wrapper", false)]
    [InlineData("A?", "A?", "wrapper-all", true)]
    [InlineData("A?", "A?", "hook-wrapper", true)]
    public async Task Request_union_preserves_guarded_stage_contracts(string route, string contract, string pipeline, bool returnsNull)
    {
        var wrapper = pipeline is "wrapper" or "wrapper-all" or "hook-wrapper";
        var before = pipeline != "wrapper";
        var all = pipeline is "sync-all" or "async-all" or "factory" or "wrapper-all" or "hook-wrapper";
        var async = pipeline is not ("sync-before" or "sync-all");
        var stages = pipeline switch
        {
            "wrapper" => "Stage.Wrapper<Wrap>()",
            "wrapper-all" => "Stage.Wrapper<Wrap>(), Stage.Hook<Hook>()",
            "hook-wrapper" => "Stage.Hook<Hook>(), Stage.Wrapper<Wrap>()",
            "factory" => "Stage.Hook<Hook, Factory>()",
            _ => "Stage.Hook<Hook>()"
        };
        var phase = async ? "IAsyncSend" : "ISend";
        var callbacks = all ? $", {phase}ResponseTransform<{contract}, int>, {phase}ExceptionObserver<{contract}>, {phase}FinallyObserver<{contract}>" : "";
        var beforeValue = returnsNull ? "null" : "request";
        var beforeMethod = async ? $"ValueTask<{contract}> BeforeAsync({contract} request, CancellationToken token) {{ Probe.Before++; return new({beforeValue}); }}"
            : $"{contract} Before({contract} request, CancellationToken token) {{ Probe.Before++; return {beforeValue}; }}";
        if (async && returnsNull)
            beforeMethod = $"async ValueTask<{contract}> BeforeAsync({contract} request, CancellationToken token) {{ await Task.Yield(); Probe.Before++; return null; }}";
        var after = async ? $"ValueTask<int> AfterAsync({contract} request, int response, CancellationToken token) {{ Probe.After++; return new(response); }}"
            : $"int After({contract} request, int response, CancellationToken token) {{ Probe.After++; return response; }}";
        var onException = async ? "ValueTask OnExceptionAsync" : "void OnException";
        var finallyMethod = async ? "ValueTask FinallyAsync" : "void Finally";
        var completed = async ? "return default;" : "";
        var allMethods = all ? $$"""
            public {{after}}
            public {{onException}}({{contract}} request, Exception error, CancellationToken token)
            {
                Probe.Errors++;
                Probe.ErrorRequest = request;
                Probe.Error = error;
                {{completed}}
            }
            public {{finallyMethod}}({{contract}} request, SendExitInfo exit, CancellationToken token)
            {
                Probe.Finally++;
                Probe.FinallyRequest = request;
                Probe.Exit = exit;
                {{completed}}
            }
            """ : "";
        var hook = before ? $$"""
            public sealed class Hook : {{phase}}RequestTransform<{{contract}}>{{callbacks}}
            {
                public {{beforeMethod}}
                {{allMethods}}
            }
            """ : "";
        var factory = pipeline == "factory" ? $$"""
            public sealed class Factory : IAsyncBorrowedSessionFactory<{{contract}}, Hook>
            {
                private readonly Hook _session = new();
                public ValueTask<Hook> CreateAsync({{contract}} request, CancellationToken token)
                {
                    if (request == null) throw new InvalidOperationException("Factory received null.");
                    Probe.Factory++;
                    return new(_session);
                }
            }
            """ : "";
        var wrapperSource = wrapper ? $$"""
            public sealed class Wrap : IAsyncSendWrapper<{{contract}}, int>
            {
                public ValueTask<int> InvokeAsync<TNext>({{contract}} request, TNext next, CancellationToken token)
                    where TNext : IAsyncSendContinuation<{{contract}}, int>
                {
                    Probe.Wrapper++;
                    return next.InvokeAsync(request, token);
                }
            }
            """ : "";
        var cases = route == "A" ? GuardedUnionCases.Replace(
                "public sealed class CaseHandler : IRequestHandler<A, int>, IRequestHandler<B, int>",
                "#nullable disable warnings\npublic sealed class CaseHandler : IRequestHandler<A?, int>, IRequestHandler<B, int>\n#nullable enable warnings",
                StringComparison.Ordinal)
            .Replace("HandleAsync(A request", "HandleAsync(A? request", StringComparison.Ordinal) : GuardedUnionCases;
        var source = UnionCompositionImports + "using Zendiator.Generated.App;\n" + cases + $$"""

            public union Choice(A, B);
            [ZendiatorComposition("stages")] public sealed class App;
            public static class Probe
            {
                public static int Before, After, Errors, Finally, Factory, Wrapper;
                public static A? ErrorRequest, FinallyRequest;
                public static Exception? Error;
                public static SendExitInfo Exit;
            }
            {{hook}}
            {{factory}}
            {{wrapperSource}}

            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    var services = new ServiceCollection();
                    services.AddZendiator<App>(c =>
                    {
                        c.Handlers<{{route}}>(DispatchFamily.SendAsync, typeof(CaseHandler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
                        c.Pipeline<{{route}}>(DispatchFamily.SendAsync, {{stages}});
                        c.RequestUnion<Choice>();
                    });
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<IZendiator>();
                    var request = new A();
                    return [await Invoke(() => sender.SendAsync(request)),
                        await Invoke(() => sender.SendAsync(new Choice(request))), CaseHandler.ACount,
                        Probe.Before, Probe.After, Probe.Errors, Probe.Finally, Probe.Wrapper, Probe.Factory];

                    async Task<int> Invoke(Func<ValueTask<int>> send)
                    {
                        Probe.ErrorRequest = Probe.FinallyRequest = request;
                        {{(all ? "Probe.Exit = new(true, null);" : "")}}
                        try
                        {
                            var result = await send();
                            {{(all ? """
                            if (!ReferenceEquals(request, Probe.FinallyRequest) || !Probe.Exit.Success || Probe.Exit.Error != null)
                                throw new InvalidOperationException("Unexpected success callbacks.");
                            """ : "")}}
                            return result;
                        }
                        catch (ArgumentNullException error) when (error.ParamName == "request")
                        {
                            {{(all ? """
                            if (Probe.ErrorRequest != null || Probe.FinallyRequest != null || Probe.Exit.Success ||
                                !ReferenceEquals(error, Probe.Error) || !ReferenceEquals(error, Probe.Exit.Error))
                                throw new InvalidOperationException("Unexpected exception or finally callbacks.", error);
                            """ : "")}}
                            return -1;
                        }
                    }
                }
            }
            """;
        var output = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource, source], generate: true);
        AssertSdk11Diagnostics(output, []);
        var values = await RunSdk11(output);
        var result = returnsNull ? -1 : 11;
        Assert.Equal([result, result, returnsNull ? 0 : 2, before ? 2 : 0, all && !returnsNull ? 2 : 0,
            all && returnsNull ? 2 : 0, all ? 2 : 0, wrapper && pipeline != "hook-wrapper" ? 2 : 0, pipeline == "factory" ? 2 : 0], values);
    }

    [Net11CompilerTheory]
    [InlineData("request", "compatible contract for request")]
    [InlineData("response", "response/item type different")]
    [InlineData("wrapper-response", "response/item type different")]
    [InlineData("factory-request", "requires one explicit session factory contract")]
    [InlineData("factory-session", "requires one explicit session factory contract")]
    [InlineData("exception", "must accept a null request in Exception")]
    [InlineData("finally", "must accept a null request in Finally")]
    [InlineData("oblivious", null)]
    public async Task Request_union_validates_stage_and_factory_nullability(string scenario, string? message)
    {
        var oblivious = scenario == "oblivious";
        var request = oblivious ? "Box<string?>" : "Box<string>";
        var result = scenario == "response" ? "Reply<string>" : "string";
        var pipeline = scenario switch
        {
            "wrapper-response" => "c.Pipeline<Box<string>>(DispatchFamily.SendAsync, Stage.Wrapper<StageProbe>());",
            "factory-request" or "factory-session" => "",
            _ => $"c.Pipeline<{request}>(DispatchFamily.SendAsync, Stage.Hook<StageProbe>());"
        };
        var handler = scenario is "factory-request" or "factory-session"
            ? "HandlerEntry.Session<CaseHandler<string>, Factory>()" : "typeof(CaseHandler<string>)";
        var declaration = scenario switch
        {
            "request" => """
                public sealed class StageProbe : ISendRequestTransform<Box<string?>>
                {
                    public Box<string?> Before(Box<string?> request, CancellationToken token) => request;
                }
                """,
            "response" => """
                public sealed class StageProbe : IAsyncSendResponseTransform<Box<string>, Reply<string?>>
                {
                    public ValueTask<Reply<string?>> AfterAsync(Box<string> request, Reply<string?> response, CancellationToken token) => new(response);
                }
                """,
            "wrapper-response" => """
                public sealed class StageProbe : IAsyncSendWrapper<Box<string>, string?>
                {
                    public ValueTask<string?> InvokeAsync<TNext>(Box<string> request, TNext next, CancellationToken token)
                        where TNext : IAsyncSendContinuation<Box<string>, string?> => next.InvokeAsync(request, token);
                }
                """,
            "factory-request" or "factory-session" => $$"""
                public sealed class Factory : IBorrowedSessionFactory<{{(scenario == "factory-request" ? "Box<string?>, CaseHandler<string>" : "Box<string>, CaseHandler<string?>")}}>
                {
                    public {{(scenario == "factory-request" ? "CaseHandler<string> Create(Box<string?>" : "CaseHandler<string?> Create(Box<string>")}} request, CancellationToken token) => new();
                }
                """,
            "exception" or "finally" => $$"""
                public sealed class StageProbe : IAsyncSendRequestTransform<Box<string>?>,
                    {{(scenario == "exception" ? "ISendExceptionObserver<Box<string>>" : "ISendFinallyObserver<Box<string>>")}}
                {
                    public ValueTask<Box<string>?> BeforeAsync(Box<string>? request, CancellationToken token) => new(request);
                    {{(scenario == "exception" ? "public void OnException(Box<string> request, Exception error, CancellationToken token) { }" :
                        "public void Finally(Box<string> request, SendExitInfo exit, CancellationToken token) { }")}}
                }
                """,
            _ => """
                #nullable disable annotations
                public sealed class StageProbe : ISendRequestTransform<Box<string>>
                {
                    public Box<string> Before(Box<string> request, CancellationToken token) => request;
                }
                #nullable enable annotations
                """
        };
        var source = UnionCompositionImports + $$"""
            public sealed class Reply<T>;
            public sealed class Box<T> : IRequest<{{result}}>;
            public readonly struct B : IRequest<{{result}}>;
            public union Choice({{request}}, B);
            [Handler]
            public sealed class CaseHandler<T> : IRequestHandler<{{request}}, {{result}}>, IRequestHandler<B, {{result}}>
            {
                public ValueTask<{{result}}> HandleAsync({{request}} request, CancellationToken token) => new({{(scenario == "response" ? "new Reply<string>()" : "\"a\"")}});
                public ValueTask<{{result}}> HandleAsync(B request, CancellationToken token) => new({{(scenario == "response" ? "new Reply<string>()" : "\"b\"")}});
            }
            {{declaration}}
            [ZendiatorComposition("stage-types")] public sealed class App;
            public static class Registration
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<{{request}}>(DispatchFamily.SendAsync, {{handler}});
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler<string>));
                    {{pipeline}}
                    c.RequestUnion<Choice>();
                });
            }
            """;
        var output = await CompileSdk11(11, [source], generate: true);
        if (message == null)
        {
            AssertSdk11Diagnostics(output, []);
            Assert.Contains(output.Generated, file => file.Contains("global::Choice request", StringComparison.Ordinal));
        }
        else
        {
            const string union = "ZEN0035: Request union global::Choice case global::Box<string>";
            var stage = output.Messages.Split('\n').Single(line => line.Contains("error ZEN0026:", StringComparison.Ordinal));
            Assert.Contains(message, stage);
            AssertSdk11Diagnostics(output, [], output.Messages.IndexOf("ZEN0026", StringComparison.Ordinal) < output.Messages.IndexOf("ZEN0035", StringComparison.Ordinal)
                ? ["ZEN0026", union] : [union, "ZEN0026"]);
            Assert.DoesNotContain(output.Generated, file => file.Contains("namespace Zendiator.Generated.App", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Request_union_keeps_unrelated_closed_route_diagnostics_and_execution()
    {
        const string requests = """
            public sealed class A : IRequest<int>;
            public readonly struct B : IRequest<int>;
            """;
        var producer = ClosedUnionSource(requests, ["A", "B"]);
        var contracts = EmitContracts(producer, "SideRouteContracts");
        using var contractStream = new MemoryStream(contracts);
        AssemblyLoadContext.Default.LoadFromStream(contractStream);

        string? controlRoute = null;
        foreach (var register in new[] { false, true })
        {
            var input = AllowPipelineWarning(Compilation(Consumer(register, "Side", execute: true), $"SideRoute_{register}")
                .AddReferences(MetadataReference.CreateFromImage(contracts)));
            var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            Assert.Empty(diagnostics);
            Assert.Equal(["CS8604"], CompilerDiagnosticIds(output));
            var route = Assert.Single(driver.GetRunResult().Results.Single().GeneratedSources, file =>
                file.HintName.StartsWith("Zendiator.Route.", StringComparison.Ordinal) &&
                file.SourceText.ToString().Contains("SendAsync(global::UnionRegression.Side request,", StringComparison.Ordinal)).SourceText.ToString();
            controlRoute ??= route;
            Assert.Equal(controlRoute, route);
            var results = await RunCompiledUnion<int[]>(output);
            Assert.Equal([3, 1, 1], results);
        }

        var matching = Compilation(Consumer(register: true, "A", execute: false))
            .AddReferences(MetadataReference.CreateFromImage(contracts));
        var rejected = Driver().RunGeneratorsAndUpdateCompilation(matching, out var rejectedOutput, out var rejection);
        Assert.Equal(["ZEN0026", "ZEN0035"], rejection.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        Assert.Contains(rejection, diagnostic => diagnostic.Id == "ZEN0026" && diagnostic.GetMessage().Contains("Finally", StringComparison.Ordinal));
        Assert.Empty(CompilerDiagnosticIds(rejectedOutput));
        Assert.DoesNotContain(rejected.GetRunResult().Results.Single().GeneratedSources,
            file => file.SourceText.ToString().Contains("UnionRegression.Generated.App", StringComparison.Ordinal));

        var malformed = producer.Replace("public object? Value { get; }", "private readonly object? stored; public object? Value => stored;", StringComparison.Ordinal)
            .Replace("=> Value = value;", "=> stored = value;", StringComparison.Ordinal);
        var malformedInput = Compilation(Consumer(register: true, "A", execute: false))
            .AddReferences(MetadataReference.CreateFromImage(EmitContracts(malformed, "InvalidSideRouteContracts")));
        Assert.Empty(CompilerDiagnosticIds(AssertRejectedUnion(malformedInput, "compiler-generated getter", "UnionRegression", "c.RequestUnion<Choice>()")));

        static string Consumer(bool register, string request, bool execute) => UnionCompositionImports + "\nusing UnionContracts;\n" + $$"""
            namespace UnionRegression;

            public sealed class Side : IRequest<int>;
            [ZendiatorComposition("app")] public sealed class App;
            [Handler]
            public sealed class Handler : IRequestHandler<Side, int>, IRequestHandler<A, int>, IRequestHandler<B, int>
            {
                public static int SideCalls;
                public ValueTask<int> HandleAsync(Side request, CancellationToken token) { SideCalls++; return new(3); }
                public ValueTask<int> HandleAsync(A request, CancellationToken token) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(2);
            }
            public sealed class Hook : ISendRequestTransform<{{request}}?>, ISendFinallyObserver<{{request}}>
            {
                public static int Cleanups;
                public {{request}}? Before({{request}}? request, CancellationToken token) => request;
                public void Finally({{request}} request, SendExitInfo exit, CancellationToken token) => Cleanups++;
            }
            public static class Dispatch
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<A>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Handlers<Side>(DispatchFamily.SendAsync, typeof(Handler));
                    c.Pipeline<{{request}}>(DispatchFamily.SendAsync, Stage.Hook<Hook>());
                    {{(register ? "c.RequestUnion<Choice>();" : "")}}
                });
                {{(execute ? """
                    public static async Task<int[]> Run()
                    {
                        var services = new ServiceCollection();
                        Add(services);
                        await using var provider = services.BuildServiceProvider();
                        await using var scope = provider.CreateAsyncScope();
                        var mediator = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                        return [await mediator.SendAsync(new Side()), Handler.SideCalls, Hook.Cleanups];
                    }
                    """ : "")}}
            }
            """;
    }

    [Fact]
    public async Task Request_union_shares_an_open_route_and_leaves_disjoint_open_pipelines_unchanged()
    {
        var contracts = ClosedUnionAssembly("OpenRouteContracts", """
            public sealed record Box<T>(int Number) : IRequest<int>;
            public readonly struct B : IRequest<int>;
            """, "Box<string>", "B");
        var reference = MetadataReference.CreateFromImage(contracts);
        var shared = Compilation(Consumer("c.Handlers(typeof(Box<>), DispatchFamily.SendAsync, typeof(BoxHandler<>));", register: true, execute: true),
            "SharedOpenRoute").AddReferences(reference);
        var results = await RunUnionHandlerTest<int[]>(shared, contracts);
        Assert.Equal([11, 22, 1, 1], results);

        string[]? expectedWarnings = null;
        foreach (var register in new[] { false, true })
        {
            var input = AllowPipelineWarning(Compilation(Consumer("""
                c.Handlers<Box<string>>(DispatchFamily.SendAsync, typeof(BoxHandler<string>));
                c.Handlers(typeof(Box<>), DispatchFamily.SendAsync, typeof(ListHandler<>));
                c.Pipeline(typeof(Box<>), DispatchFamily.SendAsync, Stage.Hook(typeof(ListHook<>)));
                """, register, execute: false)).AddReferences(reference));
            var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            Assert.Empty(diagnostics);
            var warnings = CompilerDiagnosticIds(output);
            expectedWarnings ??= warnings;
            Assert.NotEmpty(warnings);
            Assert.All(warnings, warning => Assert.Equal("CS8604", warning));
            Assert.Equal(expectedWarnings, warnings);
            Assert.Equal(register, driver.GetRunResult().Results.Single().GeneratedSources
                .Any(file => file.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal)));
        }

        static string Consumer(string handlers, bool register, bool execute) =>
            UnionCompositionImports + "\nusing System.Collections.Generic;\nusing UnionContracts;\n" + $$"""
            namespace UnionRegression;

            [ZendiatorComposition("app")] public sealed class App;
            [Handler]
            public sealed class BoxHandler<T> : IRequestHandler<Box<T>, int>
            {
                public static int Calls;
                public ValueTask<int> HandleAsync(Box<T> request, CancellationToken token) { Calls++; return new(request.Number); }
            }
            [Handler]
            public sealed class ListHandler<T> : IRequestHandler<Box<List<T>>, int>
            {
                public ValueTask<int> HandleAsync(Box<List<T>> request, CancellationToken token) => new(request.Number);
            }
            [Handler]
            public sealed class Other : IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(33);
            }
            public sealed class ListHook<T> : IAsyncSendRequestTransform<Box<List<T>>?>, IAsyncSendResponseTransform<Box<List<T>>, int>,
                IAsyncSendExceptionObserver<Box<List<T>>?>, IAsyncSendFinallyObserver<Box<List<T>>>
            {
                public ValueTask<Box<List<T>>?> BeforeAsync(Box<List<T>>? request, CancellationToken token) => new(request);
                public ValueTask<int> AfterAsync(Box<List<T>> request, int result, CancellationToken token) => new(result);
                public ValueTask OnExceptionAsync(Box<List<T>>? request, Exception error, CancellationToken token) => default;
                public ValueTask FinallyAsync(Box<List<T>> request, SendExitInfo exit, CancellationToken token) => default;
            }
            public static class Dispatch
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    {{handlers}}
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Other));
                    {{(register ? "c.RequestUnion<Choice>();" : "")}}
                });
                {{(execute ? """
                    public static async Task<int[]> Run()
                    {
                        var services = new ServiceCollection();
                        Add(services);
                        await using var provider = services.BuildServiceProvider();
                        await using var scope = provider.CreateAsyncScope();
                        var mediator = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                        return [await mediator.SendAsync(new Choice(new Box<string>(11))),
                            await mediator.SendAsync(new Box<int>(22)), BoxHandler<string>.Calls, BoxHandler<int>.Calls];
                    }
                    """ : "")}}
            }
            """;
    }

    private static CSharpCompilation AllowPipelineWarning(CSharpCompilation input) => input.WithOptions(input.Options
        .WithGeneralDiagnosticOption(ReportDiagnostic.Error)
        .WithSpecificDiagnosticOptions(input.Options.SpecificDiagnosticOptions.SetItem("CS8604", ReportDiagnostic.Warn)));

    private static string[] CompilerDiagnosticIds(Compilation output) => output.GetDiagnostics()
        .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal).ToArray();

    [Net11CompilerFact]
    public async Task Request_union_replays_constrained_oblivious_registrations_and_guards_defaults()
    {
        const string contracts = UnionCompositionImports + """
            public interface ICell<T>;
            public sealed class Cell<T> : ICell<T>;
            public sealed record Res<T>(int Number) where T : ICell<string?>;
            public union Choice<T>(A, B) where T : ICell<string?>;
            public union Other<T>(A, B);
            #nullable disable annotations
            public sealed class A : IRequest<Res<Cell<string>>>;
            public readonly struct B : IRequest<Res<Cell<string>>>;

            [Handler]
            public sealed class CaseHandler : IRequestHandler<A, Res<Cell<string>>>, IRequestHandler<B, Res<Cell<string>>>
            {
                public static int First;
                public static int Second;
                public ValueTask<Res<Cell<string>>> HandleAsync(A request, CancellationToken token) => new(new Res<Cell<string>>(++First + 10));
                public ValueTask<Res<Cell<string>>> HandleAsync(B request, CancellationToken token) => new(new Res<Cell<string>>(++Second + 20));
            }
            """;
        const string app = UnionCompositionImports + """
            using Zendiator.Generated.App;
            [ZendiatorComposition("constrained")] public sealed class App;
            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    var services = new ServiceCollection();
                    services.AddZendiator<App>(c =>
                    {
                        c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler));
                        c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
            #nullable disable annotations
                        c.RequestUnion<Choice<Cell<string>>>();
            #nullable enable annotations
                        c.RequestUnion<Other<string?>>();
                    });
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<IZendiator>();
                    var concrete = (global::Zendiator.Generated.App.Zendiator)sender;
                    CaseHandler.First = CaseHandler.Second = 0;
            #nullable disable annotations
                    Choice<Cell<string>> first = new A(), second = new B(), empty = default;
            #nullable enable annotations
                    int rejected;
                    try
                    {
                        _ = await sender.SendAsync(empty);
                        rejected = -1;
                    }
                    catch (ArgumentException error) when (error.ParamName == "request")
                    {
                        rejected = CaseHandler.First + CaseHandler.Second;
                    }
                    return [rejected, (await sender.SendAsync(first)).Number, (await concrete.SendAsync(second)).Number,
                        (await sender.SendAsync(new Other<string?>(new B()))).Number,
                        (await concrete.SendAsync(new Other<string?>(new A()))).Number, CaseHandler.First, CaseHandler.Second];
                }
            }
            """;
        string[] producerSources = [UnionMarkerSource, UnionInterfaceSource, contracts];
        var producer = await CompileSdk11(10, producerSources, generate: false);
        AssertSdk11Diagnostics(producer, []);
        var source = await CompileSdk11(10, [.. producerSources, app], generate: true);
        AssertSdk11Diagnostics(source, []);
        var sourceResults = await RunSdk11(source);
        Assert.Equal([0, 11, 21, 22, 12, 2, 2], sourceResults);
        foreach (var image in new[] { producer.Reference, producer.Implementation })
        {
            var output = await CompileSdk11(10, [app], generate: true, (image, null));
            AssertSdk11Diagnostics(output, []);
            var results = await RunSdk11(output, image == producer.Reference ? [producer.Implementation] : []);
            Assert.Equal([0, 11, 21, 22, 12, 2, 2], results);
        }
    }

    [Net11CompilerTheory]
    [InlineData("string", "string", false, false)]
    [InlineData("string?", "string", true, false)]
    [InlineData("string", "string?", true, false)]
    [InlineData("string?", "string", true, true)]
    [InlineData("string", "string?", true, true)]
    public async Task Request_union_matches_substituted_case_annotations_to_the_closed_handler(string caseType, string handlerType, bool rejected, bool handlerMismatch)
    {
        var argument = rejected ? caseType : DisableAnnotations(caseType);
        var route = handlerMismatch ? caseType : handlerType;
        var source = UnionCompositionImports + $$"""
            public sealed record Box<T>(int Number) : IRequest<int>;
            public readonly struct B : IRequest<int>;
            public union Choice<T>(Box<T>, B);
            [ZendiatorComposition("closedAnnotations")] public sealed class App;
            [Handler]
            public sealed class CaseHandler : IRequestHandler<Box<{{handlerType}}>, int>, IRequestHandler<B, int>
            {
                public static int Count;
                public ValueTask<int> HandleAsync(Box<{{handlerType}}> request, CancellationToken token) { Count++; return new(request.Number); }
                public ValueTask<int> HandleAsync(B request, CancellationToken token) => new(29);
            }
            public static class Registration
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers<Box<{{route}}>>(DispatchFamily.SendAsync, typeof(CaseHandler));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
                    c.RequestUnion<Choice<{{argument}}>>();
                });
            }
            """;
        const string dispatch = UnionCompositionImports + """
            using Zendiator.Generated.App;
            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Add(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<IZendiator>();
                    var concrete = (global::Zendiator.Generated.App.Zendiator)sender;
                    return [await sender.SendAsync(new Choice<string>(new Box<string>(17))),
                        await concrete.SendAsync(new Choice<string?>(new B())), CaseHandler.Count];
                }
            }
            """;
        var output = await CompileSdk11(10, rejected ? [UnionMarkerSource, UnionInterfaceSource, source] :
            [UnionMarkerSource, UnionInterfaceSource, source, dispatch], generate: true);
        if (rejected)
        {
            var reason = handlerMismatch ? "is incompatible with its typed SendAsync handler contract" : "needs its own typed SendAsync handler route";
            AssertSdk11Diagnostics(output, [], $"ZEN0035: Request union global::Choice<{caseType}> case global::Box<{caseType}> {reason}");
            Assert.DoesNotContain(output.Generated, text => text.Contains("namespace Zendiator.Generated.App", StringComparison.Ordinal));
        }
        else
        {
            AssertSdk11Diagnostics(output, []);
            var results = await RunSdk11(output);
            Assert.Equal([17, 29, 1], results);
        }
    }

    [Net11CompilerTheory]
    [InlineData("fixed", false)]
    [InlineData("nested", false)]
    [InlineData("repeated", false)]
    [InlineData("base", false)]
    [InlineData("base", true)]
    [InlineData("two-clauses", false)]
    [InlineData("oblivious-interface", false)]
    [InlineData("nullable-class", false)]
    [InlineData("nullable-request", false)]
    [InlineData("nullable-interface", false)]
    [InlineData("nested-class", false)]
    [InlineData("nested-generic-class", false)]
    [InlineData("handler-strict", false)]
    [InlineData("handler-strict", true)]
    [InlineData("wrapper-strict", false)]
    [InlineData("wrapper-strict", true)]
    public async Task Request_union_projects_open_patterns_and_constraints(string shape, bool rejected)
    {
        var (handlerPattern, casePattern, request, arguments, constraint, oblivious) = shape switch
        {
            "fixed" => ("Pair<T,string>", "Pair<T,string?>", "Pair<int,string?>", "int", "", true),
            "nested" => ("Pair<T,Bx<string>>", "Pair<T,Bx<string?>>", "Pair<int,Bx<string?>>", "int", "", true),
            "repeated" => ("Pair<T[],T[]>", "Pair<T[],T[]?>", "Pair<int[],int[]?>", "int", "", true),
            "base" => ("Box<T>", "Box<T>", rejected ? "Box<object>" : "Box<Sub?>", rejected ? "object" : "Sub?", "where T : Base", true),
            "two-clauses" => ("Pair<T,U>", "Pair<T,U>", "Pair<Sub?,string?>", "Sub?,string?", "where T : Base\n#nullable enable annotations\nwhere U : class?", true),
            "oblivious-interface" => ("Box<T>", "Box<T>", "Box<ContractLeaf?>", "ContractLeaf?", "where T : IRequest<string>", true),
            "nullable-class" => ("Box<T>", "Box<T>", "Box<ParentLeaf?>", "ParentLeaf?", "where T : Parent<string?>?", false),
            "nullable-request" => ("Box<T>?", "Box<T>", "Box<string>", "string", "", false),
            "nullable-interface" => ("Box<T>", "Box<T>", "Box<ContractLeaf?>", "ContractLeaf?", "where T : IRequest<string?>?", false),
            "nested-class" => ("Box<T>", "Box<T>", "Box<InnerLeaf>", "InnerLeaf", "where T : Out<string>.Inner", false),
            "nested-generic-class" => ("Box<T>", "Box<T>", "Box<NestedLeaf>", "NestedLeaf", "where T : Out<string>.Nested<int>", false),
            _ => ("Box<T>", "Box<T>", rejected ? "Box<Sub?>" : "Box<Sub>", rejected ? "Sub?" : "Sub",
                shape == "handler-strict" ? "where T : Base" : "where T : Base?", false)
        };
        var parameters = shape == "two-clauses" ? "T,U" : "T";
        var unboundHandler = shape == "two-clauses" ? "Handler<,>" : "Handler<>";
        var unboundRequest = request.StartsWith("Pair<", StringComparison.Ordinal) ? "Pair<,>" : "Box<>";
        var wrapper = shape is "handler-strict" or "wrapper-strict";
        var stage = wrapper ? "c.Pipeline(typeof(Box<>), DispatchFamily.SendAsync, Stage.Wrapper(typeof(Wrapper<>)));" : "";
        var choice = $"Choice<{arguments}>";
        var contracts = UnionCompositionImports + $$"""
            public sealed record Box<T>(int Number) : IRequest<int>;
            public sealed record Pair<T,U>(int Number) : IRequest<int>;
            public sealed class Bx<T>;
            public readonly struct B : IRequest<int>;
            public class Base;
            public sealed class Sub : Base;
            public class Parent<T>;
            public sealed class ParentLeaf : Parent<string?>;
            public sealed class ContractLeaf : IRequest<string?>;
            public class Out<T>
            {
                public class Inner;
                public class Nested<U>;
            }
            public sealed class InnerLeaf : Out<string>.Inner;
            public sealed class NestedLeaf : Out<string>.Nested<int>;
            public union Choice<{{parameters}}>({{casePattern}}, B);

            {{(oblivious ? "#nullable disable annotations" : "")}}
            [Handler]
            {{(shape == "nullable-request" ? "#nullable disable warnings" : "")}}
            public {{(shape == "nullable-request" ? "" : "sealed ")}}class Handler<{{parameters}}> : IRequestHandler<{{handlerPattern}}, int> {{constraint}}
            {{(shape == "nullable-request" ? "#nullable enable warnings" : "")}}
            {
                public static int Count;
                public ValueTask<int> HandleAsync({{handlerPattern}} request, CancellationToken token)
                {
                    Count++;
                    {{(shape == "nullable-request" ? "ArgumentNullException.ThrowIfNull(request);" : "")}}
                    return new(request.Number);
                }
            }
            #nullable enable annotations
            [Handler]
            public sealed class Other : IRequestHandler<B, int>
            {
                public static int Count;
                public ValueTask<int> HandleAsync(B request, CancellationToken token) { Count++; return new(43); }
            }

            public sealed class Wrapper<T> : IAsyncSendWrapper<Box<T>,int> where T : {{(shape == "wrapper-strict" ? "Base" : "Base?")}}
            {
                public static int Count;
                public ValueTask<int> InvokeAsync<TNext>(Box<T> request, TNext next, CancellationToken token)
                    where TNext : IAsyncSendContinuation<Box<T>, int>
                {
                    Count++;
                    return next.InvokeAsync(request, token);
                }
            }
            [ZendiatorComposition("open")] public sealed class App;
            [ZendiatorComposition("sibling")] public sealed class Sibling;

            public static class Registration
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    c.Handlers(typeof({{unboundRequest}}), DispatchFamily.SendAsync, typeof({{unboundHandler}}));
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Other));
                    {{stage}}
                    c.RequestUnion<{{choice}}>();
                });
                public static void AddSibling(IServiceCollection services) => services.AddZendiator<Sibling>(c =>
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Other)));
            }
            """;
        var calls = UnionCompositionImports + $$"""
            using Zendiator.Generated.App;
            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Add(services);
                    Registration.AddSibling(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<IZendiator>();
                    var concrete = (global::Zendiator.Generated.App.Zendiator)sender;
                    return [await sender.SendAsync(new {{request}}(37)), await concrete.SendAsync(new {{request}}(38)),
                        await sender.SendAsync(new {{choice}}(new {{request}}(39))),
                        await concrete.SendAsync(new {{choice}}(new {{request}}(40))),
                        await sender.SendAsync(new {{choice}}(new B())), Handler<{{arguments}}>.Count, Other.Count,
                        {{(wrapper ? $"Wrapper<{arguments}>.Count" : "0")}}];
                }
            }
            """;

        var output = await CompileSdk11(10, rejected ? [UnionMarkerSource, UnionInterfaceSource, contracts] :
            [UnionMarkerSource, UnionInterfaceSource, contracts, calls], generate: true);
        Assert.Contains(output.Generated, text => text.Contains("namespace Zendiator.Generated.Sibling", StringComparison.Ordinal));
        if (rejected)
        {
            var rejectedArgument = arguments == "Sub?" ? "global::Sub?" : arguments;
            AssertSdk11Diagnostics(output, [], $"ZEN0035: Request union global::Choice<{rejectedArgument}> case global::Box<{rejectedArgument}>");
            var line = contracts[..contracts.IndexOf($"c.RequestUnion<{choice}>", StringComparison.Ordinal)].Count(c => c == '\n') + 1;
            Assert.Contains($"Source2.cs({line},", output.Messages);
            Assert.DoesNotContain(output.Generated, text => text.Contains("namespace Zendiator.Generated.App", StringComparison.Ordinal));
        }
        else
        {
            AssertSdk11Diagnostics(output, []);
            var results = await RunSdk11(output);
            Assert.Equal([37, 38, 39, 40, 43, 4, 1, wrapper ? 4 : 0], results);
        }
    }

    [Net11CompilerTheory]
    [InlineData("eager")]
    [InlineData("wrapper")]
    [InlineData("struct")]
    [InlineData("factory")]
    public async Task Request_union_selects_closed_services_with_oblivious_generic_arguments(string selection)
    {
        var registration = selection switch
        {
            "eager" => """
                c.AddHandler<CaseHandler<Cell<string>>>();
                c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler<Cell<string>>));
                c.Pipeline<A>(DispatchFamily.SendAsync, Stage.Hook<Hook<Cell<string>>>());
                """,
            "wrapper" => """
                c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler<Cell<string>>));
                c.Pipeline<A>(DispatchFamily.SendAsync, Stage.Wrapper<Wrapper<Cell<string>>>());
                """,
            "factory" => "c.Handlers<A>(DispatchFamily.SendAsync, HandlerEntry.Session<CaseHandler<Cell<string>>, Factory<Cell<string>>>());",
            _ => "c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler<Cell<string>>));"
        };
        var factory = selection == "factory" ? """
            public sealed class Factory<T> : IBorrowedSessionFactory<A, CaseHandler<T>> where T : ICell<string?>
            {
                private readonly CaseHandler<T> _handler = new();
                public CaseHandler<T> Create(A request, CancellationToken token) { Counts.Factory++; return _handler; }
            }
            """ : "";
        var source = UnionCompositionImports + $$"""
            using Zendiator.Generated.App;
            public interface ICell<T>;
            public sealed class Cell<T> : ICell<T>;
            public sealed record A(int Number) : IRequest<int>;
            public readonly struct B : IRequest<int>;
            public union Choice(A, B);

            public static class Counts
            {
                public static int Constructed, Handler, Other, Hook, Wrapper, Factory;
            }
            [Handler]
            public {{(selection == "struct" ? "readonly struct" : "sealed class")}} CaseHandler<T> : IRequestHandler<A, int> where T : ICell<string?>
            {
                public CaseHandler() { Counts.Constructed++; }
                public ValueTask<int> HandleAsync(A request, CancellationToken token) { Counts.Handler++; return new(request.Number); }
            }
            [Handler]
            public sealed class Other : IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(B request, CancellationToken token) { Counts.Other++; return new(23); }
            }
            public sealed class Hook<T> : ISendRequestTransform<A> where T : ICell<string?>
            {
                public A Before(A request, CancellationToken token) { Counts.Hook++; return request with { Number = request.Number + 1 }; }
            }
            public sealed class Wrapper<T> : IAsyncSendWrapper<A, int> where T : ICell<string?>
            {
                public ValueTask<int> InvokeAsync<TNext>(A request, TNext next, CancellationToken token) where TNext : IAsyncSendContinuation<A, int>
                {
                    Counts.Wrapper++;
                    return next.InvokeAsync(request with { Number = request.Number + 2 }, token);
                }
            }
            {{factory}}

            #nullable disable annotations
            [ZendiatorComposition("services"{{(selection == "eager" ? ", EagerDependencies = new[] { typeof(CaseHandler<Cell<string>>) }" : "")}})]
            public sealed class App;
            public static class Registration
            {
                public static void Add(IServiceCollection services) => services.AddZendiator<App>(c =>
                {
                    {{registration}}
                    c.Handlers<B>(DispatchFamily.SendAsync, typeof(Other));
                    c.RequestUnion<Choice>();
                });
            }
            #nullable enable annotations
            public static class Calls
            {
                public static async Task<int[]> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Add(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<IZendiator>();
                    var concrete = (global::Zendiator.Generated.App.Zendiator)sender;
                    return [Counts.Constructed, await sender.SendAsync(new Choice(new A(10))),
                        await concrete.SendAsync(new Choice(new A(20))), await sender.SendAsync(new Choice(new B())),
                        Counts.Handler, Counts.Other, Counts.Hook, Counts.Wrapper, Counts.Factory];
                }
            }
            """;
        var output = await CompileSdk11(10, [UnionMarkerSource, UnionInterfaceSource, source], generate: true);
        AssertSdk11Diagnostics(output, []);
        var extra = selection == "eager" ? 1 : selection == "wrapper" ? 2 : 0;
        var results = await RunSdk11(output);
        Assert.Equal([selection == "eager" ? 1 : 0, 10 + extra, 20 + extra, 23, 2, 1,
            selection == "eager" ? 2 : 0, selection == "wrapper" ? 2 : 0, selection == "factory" ? 2 : 0], results);
    }

    private static void AssertSdk11Diagnostics(Sdk11Output output, string[] compiler, params string[] generator)
    {
        var diagnostics = System.Text.RegularExpressions.Regex.Matches(output.Messages, @"\b(?:error|warning) ((?:CS|ZEN)\d+): ([^\r\n]+)");
        var generatorDiagnostics = diagnostics.Where(match => match.Groups[1].Value.StartsWith("ZEN", StringComparison.Ordinal)).ToArray();
        Assert.True(generator.Length == generatorDiagnostics.Length, output.Messages);
        foreach (var (expected, actual) in generator.Zip(generatorDiagnostics))
            Assert.True(actual.Value.Contains(expected, StringComparison.Ordinal), output.Messages);
        Assert.True(compiler.SequenceEqual(diagnostics.Where(match => match.Groups[1].Value.StartsWith("CS", StringComparison.Ordinal))
            .Select(match => match.Groups[1].Value)), output.Messages);
        Assert.True(output.ExitCode == (compiler.Length + generator.Length == 0 ? 0 : 1), output.Messages);
    }

    private static void AssertTypeAnnotations(ITypeSymbol expected, ITypeSymbol actual)
    {
        Assert.True(SymbolEqualityComparer.Default.Equals(expected, actual), $"Expected {expected}, got {actual}.");
        Assert.Equal(expected.NullableAnnotation, actual.NullableAnnotation);
        if (expected is IArrayTypeSymbol array && actual is IArrayTypeSymbol bound)
        {
            Assert.Equal(array.Rank, bound.Rank);
            AssertTypeAnnotations(array.ElementType, bound.ElementType);
        }
        else if (expected is INamedTypeSymbol named && actual is INamedTypeSymbol actualNamed)
        {
            if (named.ContainingType != null)
                AssertTypeAnnotations(named.ContainingType, actualNamed.ContainingType!);
            foreach (var (argument, boundArgument) in named.TypeArguments.Zip(actualNamed.TypeArguments))
                AssertTypeAnnotations(argument, boundArgument);
        }
    }

    [Fact]
    public void Union_preserves_nested_dynamic_from_explicitly_closed_metadata_cases()
    {
        var contracts = ClosedUnionAssembly("NestedDynamicContracts", """
            public sealed record A<T>(T Value) : IRequest<((T Data, T Mixed) Pair, int Count)>;
            public sealed record B<T>(T Value) : IRequest<((T Data, object Mixed) Pair, int Count)>;
            public static class Requests
            {
                public static Choice First() => new(new A<dynamic>("first"));
                public static Choice Second() => new(new B<dynamic>("second"));
            }
            """, "A<dynamic>", "B<dynamic>");
        var input = UnionConsumer("NestedDynamicConsumer", contracts, """
            c.Handlers<A<dynamic>>(DispatchFamily.SendAsync, typeof(CaseHandler<dynamic>));
            c.Handlers<B<dynamic>>(DispatchFamily.SendAsync, typeof(CaseHandler<dynamic>));
            """, """
            public sealed class CaseHandler<T> : IRequestHandler<A<T>, ((T Data, T Mixed) Pair, int Count)>,
                IRequestHandler<B<T>, ((T Data, object Mixed) Pair, int Count)> where T : notnull
            {
                public ValueTask<((T Data, T Mixed) Pair, int Count)> HandleAsync(A<T> request, CancellationToken ct) => new(((request.Value, request.Value), 1));
                public ValueTask<((T Data, object Mixed) Pair, int Count)> HandleAsync(B<T> request, CancellationToken ct) => new(((request.Value, request.Value), 2));
            }
            public static class Calls
            {
                public static async Task<int> Interface(Generated.App.IZendiator mediator) => (int)(await mediator.SendAsync(Requests.First())).Pair.Data.Length;
                public static async Task<int> Concrete(Generated.App.Zendiator mediator) => (int)(await mediator.SendAsync(Requests.Second())).Pair.Data.Length;
            }
            """);
        var source = input.SyntaxTrees.Single();
        input = input.ReplaceSyntaxTree(source, CSharpSyntaxTree.ParseText(source.ToString().Replace("namespace UnionRegression;",
            "namespace UnionRegression;\nusing @dynamic = global::System;", StringComparison.Ordinal), SyncParseOptions))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("global using @dynamic = System.Object; global using @var = System.String;", SyncParseOptions));
        Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        EmitContracts(output, referenceAssembly: false);
        foreach (var receiver in new[] { "IZendiator", "Zendiator" })
        {
            var union = output.GetTypeByMetadataName("UnionRegression.Generated.App." + receiver)!.GetMembers("SendAsync")
                .OfType<IMethodSymbol>().Single(method => method.Parameters[0].Type.Name == "Choice");
            var result = (INamedTypeSymbol)((INamedTypeSymbol)union.ReturnType).TypeArguments.Single();
            var pair = (INamedTypeSymbol)result.TupleElements[0].Type;
            Assert.IsAssignableFrom<IDynamicTypeSymbol>(pair.TupleElements[0].Type);
            Assert.Equal(SpecialType.System_Object, pair.TupleElements[1].Type.SpecialType);
        }
    }

    [Fact]
    public void Union_preserves_tuple_positions_inside_nested_generics_and_explicit_rest()
    {
        const string a = "Outer<(int First, string Name)[]>.Inner<((int Item1, int Kept)? Tail, (int Left, int Good) Other, " +
            "(int, int, int, int, int, int, int, int Old, int Kept) Long)>";
        const string b = "Outer<(int Second, string Name)[]>.Inner<((int, int Kept)? Tail, (int Right, int Good) Other, " +
            "ValueTuple<int, int, int, int, int, int, int, (int New, int Kept)> Long)>";
        var contracts = ClosedUnionAssembly("NestedTupleContracts", $$"""
            public sealed class Outer<T>
            {
                public sealed class Inner<U>
                {
                    public T First { get; init; } = default!;
                    public U Value { get; init; } = default!;
                }
            }
            public sealed class A : IRequest<{{a}}>;
            public readonly struct B : IRequest<{{b}}>;
            """, "A", "B");
        var input = UnionConsumer("NestedTupleConsumer", contracts, handlers: $$"""
            public sealed class CaseHandler : IRequestHandler<A, {{a}}>, IRequestHandler<B, {{b}}>
            {
                public ValueTask<{{a}}> HandleAsync(A request, CancellationToken ct) => new(new {{a}}());
                public ValueTask<{{b}}> HandleAsync(B request, CancellationToken ct) => new(new {{b}}());
            }
            public static class Calls
            {
                public static int Manual(bool first, CaseHandler handler)
                {
                    var manual = first switch { true => handler.HandleAsync(new A(), default), false => handler.HandleAsync(new B(), default) };
                    var value = manual.Result.Value;
                    return value.Tail!.Value.Item1 + value.Tail.Value.Kept + value.Other.Good + value.Long.Item9;
                }
                public static async Task<int> Interface(Generated.App.IZendiator mediator, Choice request)
                {
                    var reply = await mediator.SendAsync(request);
                    return reply.First[0].Name.Length + reply.Value.Tail!.Value.Item1 + reply.Value.Tail.Value.Kept + reply.Value.Other.Good + reply.Value.Long.Item9;
                }
                public static async Task<int> Concrete(Generated.App.Zendiator mediator, Choice request)
                {
                    var reply = await mediator.SendAsync(request);
                    return reply.Value.Tail!.Value.Kept + reply.Value.Other.Good + reply.Value.Long.Item9;
                }
            }
            """.Replace("ValueTuple<", "System.ValueTuple<", StringComparison.Ordinal));
        Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        EmitContracts(output, referenceAssembly: false);
        var tree = input.SyntaxTrees.Single();
        var local = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax>()
            .Single(variable => variable.Identifier.ValueText == "manual");
        var manual = (ILocalSymbol)output.GetSemanticModel(tree).GetDeclaredSymbol(local)!;
        foreach (var receiver in new[] { "IZendiator", "Zendiator" })
        {
            var union = output.GetTypeByMetadataName("UnionRegression.Generated.App." + receiver)!.GetMembers("SendAsync")
                .OfType<IMethodSymbol>().Single(method => method.Parameters[0].Type.Name == "Choice");
            Assert.Equal(manual.Type.ToDisplayString(SymbolUtilities.TypeFormat), union.ReturnType.ToDisplayString(SymbolUtilities.TypeFormat));
        }
    }

    [Theory]
    [InlineData(false, "string?", "string?", null)]
    [InlineData(true, "string?", "string?", null)]
    [InlineData(false, "string", "string?", "C")]
    [InlineData(true, "string", "string?", "B")]
    [InlineData(false, "(string? Name, int Count)", "(string Name, int Count)", "C")]
    [InlineData(false, "int", "int?", "C")]
    public void Request_union_uses_annotations_from_the_original_return_contract(bool reverse, string first, string second, string? rejected)
    {
        var oblivious = first.Replace("string?", "string", StringComparison.Ordinal);
        var contracts = ClosedUnionSource($$"""
            #nullable disable
            public sealed class A : IRequest<{{oblivious}}>;
            public sealed class Oblivious : IRequestHandler<A, {{oblivious}}>
            {
                public System.Threading.Tasks.ValueTask<{{oblivious}}> HandleAsync(A request, System.Threading.CancellationToken ct) => default;
            }
            #nullable enable
            public sealed class B : IRequest<{{first}}>;
            public readonly struct C : IRequest<{{second}}>;
            """, reverse ? ["A", "C", "B"] : ["A", "B", "C"]);
        var input = UnionConsumer("ObliviousConsumer", EmitContracts(contracts, "ObliviousContracts"), """
            c.AddHandler(typeof(Oblivious));
            c.Handlers<A>(DispatchFamily.SendAsync, typeof(Oblivious));
            c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<C>(DispatchFamily.SendAsync, typeof(CaseHandler));
            """, $$"""
            public sealed class CaseHandler : IRequestHandler<B, {{first}}>, IRequestHandler<C, {{second}}>
            {
                public ValueTask<{{first}}> HandleAsync(B request, CancellationToken ct) => default;
                public ValueTask<{{second}}> HandleAsync(C request, CancellationToken ct) => default;
            }
            public static class Calls
            {
                public static ValueTask<{{second}}> Send(Generated.App.IZendiator mediator, Choice request) => mediator.SendAsync(request);
                public static ValueTask<{{second}}> Send(Generated.App.Zendiator mediator, Choice request) => mediator.SendAsync(request);
            }
            """);
        if (rejected != null)
        {
            AssertRejectedUnion(input, $"case global::UnionContracts.{rejected} returns", "UnionRegression");
            return;
        }
        Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        EmitContracts(output, referenceAssembly: false);
        foreach (var receiver in new[] { "IZendiator", "Zendiator" })
        {
            var union = output.GetTypeByMetadataName("UnionRegression.Generated.App." + receiver)!.GetMembers("SendAsync")
                .OfType<IMethodSymbol>().Single(method => method.Parameters[0].Type.Name == "Choice");
            Assert.Equal(NullableAnnotation.Annotated, ((INamedTypeSymbol)union.ReturnType).TypeArgumentNullableAnnotations.Single());
        }
    }

    [Theory]
    [InlineData(false, "string", "string", null)]
    [InlineData(false, "string?", "string?", null)]
    [InlineData(true, "string", "string?", "case global::UnionContracts.B returns")]
    [InlineData(true, "string?", "string?", "case global::UnionContracts.A has a SendAsync result")]
    public void Request_union_response_matching_respects_nullable_contexts(bool enabled, string first, string second, string? expected)
    {
        var contracts = ClosedUnionAssembly("NullableUnionContracts", $$"""
            #nullable {{(enabled ? "enable" : "disable")}}
            public sealed class A : IRequest<string>;
            #nullable enable
            public sealed class B : IRequest<{{second}}>;
            """, "A", "B");
        var input = UnionConsumer("NullableUnionConsumer", contracts, handlers: $$"""
            public sealed class CaseHandler : IRequestHandler<A, {{first}}>, IRequestHandler<B, {{second}}>
            {
                public ValueTask<{{first}}> HandleAsync(A request, CancellationToken ct) => new("first");
                public ValueTask<{{second}}> HandleAsync(B request, CancellationToken ct) => new("second");
            }
            """);
        if (expected != null)
        {
            AssertRejectedUnion(input, expected, "UnionRegression");
            return;
        }
        Assert.Single(Run(input, true).Results.Single().GeneratedSources,
            file => file.HintName.StartsWith("Zendiator.RequestUnions.", StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_request_union_registration_reports_only_the_duplicate_site()
    {
        var input = UnionConsumer("DuplicateUnionConsumer", RequestUnionAssembly("B"), duplicate: true);
        AssertRejectedUnion(input, "requires one authoritative configuration call site", "UnionRegression");
    }

    [Theory]
    [InlineData("System.ArgumentException", false)]
    [InlineData("System.ArgumentException", true)]
    [InlineData("System.Runtime.CompilerServices.Unsafe", false)]
    [InlineData("System.Runtime.CompilerServices.Unsafe", true)]
    [InlineData("System.Runtime.InteropServices.MemoryMarshal", false)]
    [InlineData("System.Runtime.InteropServices.MemoryMarshal", true)]
    [InlineData("System.MemoryExtensions", false)]
    [InlineData("System.MemoryExtensions", true)]
    public async Task Request_union_rejects_default_with_the_framework_exception_when_guard_types_are_shadowed(string type, bool alias)
    {
        var split = type.LastIndexOf('.');
        var shadow = $$"""
            namespace {{type[..split]}};
            public sealed class {{type[(split + 1)..]}};
            """;
        var name = "UnionExceptionConsumer" + Guid.NewGuid().ToString("N");
        var contracts = RequestUnionAssembly("B", assembly: name + "Contracts");
        var input = UnionConsumer(name, contracts, handlers: """
            public sealed class CaseHandler : IRequestHandler<A, int>, IRequestHandler<B, int>
            {
                public static int Calls;
                public ValueTask<int> HandleAsync(A request, CancellationToken ct) => new(++Calls == 1 ? 1 : 3);
                public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(++Calls == 2 ? 2 : 4);
            }

            public static class Dispatch
            {
                public static async Task<(int[], int, System.Exception?)> Run()
                {
                    var services = new ServiceCollection();
                    Registration.Register(services);
                    await using var provider = services.BuildServiceProvider();
                    await using var scope = provider.CreateAsyncScope();
                    var sender = scope.ServiceProvider.GetRequiredService<Generated.App.IZendiator>();
                    int[] results = [await sender.SendAsync(new A()), await sender.SendAsync(default(B)),
                        await sender.SendAsync(new Choice(new A())), await sender.SendAsync(new Choice(default(B)))];
                    try
                    {
                        _ = sender.SendAsync(default(Choice));
                        return (results, CaseHandler.Calls, null);
                    }
                    catch (System.Exception error)
                    {
                        return (results, CaseHandler.Calls, error);
                    }
                }
            }
            """)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(shadow, SyncParseOptions));
        if (alias)
        {
            var core = input.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
            var reference = input.References.Single(item => SymbolEqualityComparer.Default.Equals(input.GetAssemblyOrModuleSymbol(item), core));
            input = input.ReplaceReference(reference, reference.WithAliases(["global", "framework"]));
        }

        Driver().RunGeneratorsAndUpdateCompilation(input.WithOptions(input.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)),
            out var output, out var diagnostics);
        Assert.Empty(diagnostics);
        using var producer = new MemoryStream(contracts);
        AssemblyLoadContext.Default.LoadFromStream(producer);
        using var consumer = new MemoryStream(EmitContracts(output, referenceAssembly: false));
        var run = AssemblyLoadContext.Default.LoadFromStream(consumer).GetType("UnionRegression.Dispatch")!.GetMethod("Run")!;
        var (results, calls, empty) = await (Task<(int[], int, Exception?)>)run.Invoke(null, null)!;
        Assert.Equal([1, 2, 3, 4], results);
        Assert.Equal(4, calls);
        Assert.Equal("request", Assert.IsType<ArgumentException>(empty).ParamName);
    }

    private static string? FindTargetingPack(int major)
    {
        var packs = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../../packs/Microsoft.NETCore.App.Ref"));
        return Directory.Exists(packs)
            ? Directory.EnumerateDirectories(packs, $"{major}.*").Select(path => Path.Combine(path, "ref", $"net{major}.0")).FirstOrDefault(Directory.Exists)
            : null;
    }

    private sealed class Net11ReferenceTheoryAttribute : TheoryAttribute
    {
        public Net11ReferenceTheoryAttribute()
        {
            if (FindTargetingPack(10) == null || FindTargetingPack(11) == null)
                Skip = "The mixed-framework compilation requires .NET 10 and .NET 11 targeting packs.";
        }
    }

    private static string? FindNet11Compiler()
    {
        var sdk = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../../sdk"));
        return Directory.Exists(sdk) ? Directory.EnumerateDirectories(sdk, "11.*")
            .Select(path => Path.Combine(path, "Roslyn", "bincore", "csc.dll")).FirstOrDefault(File.Exists) : null;
    }

    private static string? Net11CompilerSkip() => FindNet11Compiler() == null || FindTargetingPack(10) == null || FindTargetingPack(11) == null
        ? "Named union source and metadata coverage requires SDK 11 and the .NET 10 and .NET 11 targeting packs." : null;

    private sealed class Net11CompilerFactAttribute : FactAttribute
    {
        public Net11CompilerFactAttribute() => Skip = Net11CompilerSkip();
    }

    private sealed class Net11CompilerTheoryAttribute : TheoryAttribute
    {
        public Net11CompilerTheoryAttribute() => Skip = Net11CompilerSkip();
    }
    private sealed record Sdk11Output(string Name, int ExitCode, string Messages, byte[] Implementation, byte[] Reference, string[] Generated);

    private static Task<Sdk11Output> CompileSdk11(int framework, string[] sources, bool generate, params (byte[] Image, string? Alias)[] references) =>
        CompileSdk11(framework, sources, generate, "Union_" + Guid.NewGuid().ToString("N"), references);

    private static Task<Sdk11Output> CompileSdk11(int framework, string[] sources, bool generate, string name,
        params (byte[] Image, string? Alias)[] references) =>
        CompileSdk11(framework, sources, generate, name, references, executable: false);

    private static async Task<Sdk11Output> CompileSdk11(int framework, string[] sources, bool generate, string name,
        (byte[] Image, string? Alias)[] references, bool executable, bool deterministic = false, bool frameworkAlias = false)
    {
        var scratch = Directory.CreateTempSubdirectory("zendiator-sdk11-");
        try
        {
            var generated = scratch.CreateSubdirectory("generated");
            var implementation = Path.Combine(scratch.FullName, name + ".dll");
            var reference = Path.Combine(scratch.FullName, name + ".ref.dll");
            var arguments = new List<string>
            {
                "-nologo", "-langversion:15.0", executable ? "-target:exe" : "-target:library",
                "-nostdlib+", "-nullable:enable", "-warnaserror+", "-nowarn:1701,1702",
                "-features:InterceptorsNamespaces=Zendiator.Generated.Interceptors",
                $"-out:\"{implementation}\"", $"-refout:\"{reference}\""
            };
            if (deterministic)
            {
                arguments.Add("-deterministic+");
                arguments.Add($"-pathmap:\"{scratch.FullName}=/_/\"");
            }
            if (generate)
            {
                arguments.Add($"-analyzer:\"{typeof(ZendiatorGenerator).Assembly.Location}\"");
                arguments.Add($"-generatedfilesout:\"{generated.FullName}\"");
            }
            foreach (var item in TargetFrameworkReferences(FindTargetingPack(framework)!).Cast<PortableExecutableReference>())
            {
                arguments.Add($"-reference:\"{item.FilePath}\"");
                if (frameworkAlias && Path.GetFileName(item.FilePath) == "System.Runtime.dll")
                    arguments.Add($"-reference:framework=\"{item.FilePath}\"");
            }
            for (var i = 0; i < references.Length; i++)
            {
                var (image, alias) = references[i];
                var path = Path.Combine(scratch.FullName, $"Reference{i}.dll");
                File.WriteAllBytes(path, image);
                if (alias == null)
                    arguments.Add($"-reference:\"{path}\"");
                else
                    foreach (var nameAlias in alias.Split(','))
                        arguments.Add($"-reference:{nameAlias}=\"{path}\"");
            }
            for (var i = 0; i < sources.Length; i++)
            {
                var path = $"Source{i}.cs";
                File.WriteAllText(Path.Combine(scratch.FullName, path), sources[i]);
                arguments.Add(path);
            }
            File.WriteAllLines(Path.Combine(scratch.FullName, "compile.rsp"), arguments);
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = scratch.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(FindNet11Compiler()!);
            start.ArgumentList.Add("-noconfig");
            start.ArgumentList.Add("@compile.rsp");
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new(name, process.ExitCode, (await stdout) + (await stderr),
                File.Exists(implementation) ? File.ReadAllBytes(implementation) : [],
                File.Exists(reference) ? File.ReadAllBytes(reference) : [],
                generated.EnumerateFiles("*.cs", SearchOption.AllDirectories).Select(file => File.ReadAllText(file.FullName)).ToArray());
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static async Task<int[]> RunSdk11(Sdk11Output output, params byte[][] references)
    {
        Assert.True(output.ExitCode == 0, output.Messages);
        foreach (var image in references)
        {
            using var stream = new MemoryStream(image);
            AssemblyLoadContext.Default.LoadFromStream(stream);
        }
        using var consumer = new MemoryStream(output.Implementation);
        var assembly = AssemblyLoadContext.Default.LoadFromStream(consumer);
        var run = assembly.GetType("Calls")!.GetMethod("Run")!;
        return await (Task<int[]>)run.Invoke(null, null)!;
    }

    private static async Task<string[]> RunModernConsumer(Sdk11Output consumer, Sdk11Output? producer, params Sdk11Output[] references)
    {
        var scratch = Directory.CreateTempSubdirectory("zendiator-union-consumer-");
        try
        {
            var assembly = Path.Combine(scratch.FullName, consumer.Name + ".dll");
            File.WriteAllBytes(assembly, consumer.Implementation);
            if (producer != null)
                File.WriteAllBytes(Path.Combine(scratch.FullName, producer.Name + ".dll"), producer.Implementation);
            foreach (var reference in references)
                File.WriteAllBytes(Path.Combine(scratch.FullName, reference.Name + ".dll"), reference.Implementation);
            File.WriteAllText(Path.Combine(scratch.FullName, consumer.Name + ".runtimeconfig.json"),
                """{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"}}}""");
            foreach (var dependency in new[] { typeof(IRequest<>).Assembly, typeof(DependencyInjection.ZendiatorConfiguration).Assembly,
                typeof(IServiceCollection).Assembly, typeof(ServiceCollectionContainerBuilderExtensions).Assembly })
                File.Copy(dependency.Location, Path.Combine(scratch.FullName, Path.GetFileName(dependency.Location)));
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = scratch.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(assembly);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, await stderr);
            return (await stdout).Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static MetadataReference[] TargetFrameworkReferences(string pack) =>
        new[]
        {
            typeof(IRequest<>).Assembly.Location,
            typeof(DependencyInjection.ZendiatorConfiguration).Assembly.Location,
            typeof(IServiceCollection).Assembly.Location,
            typeof(ServiceCollectionContainerBuilderExtensions).Assembly.Location
        }.Concat(Directory.EnumerateFiles(pack, "*.dll"))
        .DistinctBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
        .Select(path => MetadataReference.CreateFromFile(path)).ToArray();

    private static CSharpCompilation UnionConsumer(string name, byte[] contracts,
        string routes = """
            c.Handlers<A>(DispatchFamily.SendAsync, typeof(CaseHandler));
            c.Handlers<B>(DispatchFamily.SendAsync, typeof(CaseHandler));
            """, string handlers = """
            public sealed class CaseHandler : IRequestHandler<A, int>, IRequestHandler<B, int>
            {
                public ValueTask<int> HandleAsync(A request, CancellationToken ct) => new(1);
                public ValueTask<int> HandleAsync(B request, CancellationToken ct) => new(2);
            }
            """, bool duplicate = false, MetadataReference[]? references = null)
    {
        var registration = $$"""
            services.AddZendiator<App>(c =>
            {
                {{routes}}
                c.RequestUnion<Choice>();
            });
            """;
        var source = $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using UnionContracts;
            using Zendiator;
            using Zendiator.DependencyInjection;

            namespace UnionRegression;

            [ZendiatorComposition("app")]
            public sealed class App;

            public static class Registration
            {
                public static void Register(IServiceCollection services)
                {
                    {{registration}}
                    {{(duplicate ? registration : "")}}
                }
            }

            [Handler]
            {{handlers}}
            """;
        return Compilation(source, name).WithReferences(references ?? References).AddReferences(MetadataReference.CreateFromImage(contracts));
    }

    private static byte[] ClosedUnionAssembly(string name, string requests, params string[] cases) =>
        EmitContracts(ClosedUnionSource(requests, cases), name);

    private static string ClosedUnionSource(string requests, string[] cases) =>
        $$"""
            using System;
            using System.Runtime.CompilerServices;
            using Zendiator;

            namespace System.Runtime.CompilerServices
            {
                internal sealed class UnionAttribute : Attribute;
                internal interface IUnion { object? Value { get; } }
            }

            namespace UnionContracts
            {
                {{requests}}

                [Union]
                public readonly struct Choice : IUnion
                {
                    public object? Value { get; }
                    {{string.Join("\n", cases.Select(type => $"[CompilerGenerated] public Choice({type} value) => Value = value;"))}}
                }
            }
            """;

    private static Compilation AssertRejectedUnion(Compilation input, string expected, string ns, string? registration = null)
    {
        var driver = Driver().RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("ZEN0035", diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage());
        if (registration != null)
            Assert.Equal(registration, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.DoesNotContain(driver.GetRunResult().Results.Single().GeneratedSources,
            file => file.SourceText.ToString().Contains(ns + ".Generated.App", StringComparison.Ordinal));
        return output;
    }

    private static byte[] RequestUnionAssembly(string secondCase, string extra = "", string ns = "UnionContracts",
        string assembly = "UnionContracts", string value = "{ get; }", string storage = "Value", bool referenceAssembly = false,
        MetadataReference? foreignMarker = null, MetadataReference[]? references = null, bool frameworkMarker = false,
        bool readonlyValue = false, MetadataReference? foreignMemberMarker = null, string? localMemberMarker = null)
    {
        var source = $$"""
            {{(foreignMarker == null ? "" : "extern alias foreign;")}}
            {{(foreignMemberMarker == null ? "" : "extern alias foreignMember;")}}
            using System;
            using System.Runtime.CompilerServices;
            using Zendiator;

            [assembly: InternalsVisibleTo("UnionShapeConsumer")]

            {{(frameworkMarker ? "" : """
                namespace System.Runtime.CompilerServices
                {
                    internal sealed class UnionAttribute : Attribute;
                    internal interface IUnion { object? Value { get; } }
                }
                """)}}
            {{localMemberMarker}}

            namespace {{ns}}
            {
                public record A : IRequest<int>;
                public sealed record Derived : A;
                public readonly record struct B : IRequest<int>, ISyncRequest<int>, IStreamRequest<int>;
                public readonly record struct Different : IRequest<string>;
                public readonly record struct NoResult : IRequest;
                public interface InvalidCase;

                [{{(foreignMarker == null ? "Union" : "foreign::System.Runtime.CompilerServices.UnionAttribute")}}]
                public struct Choice : IRequest<int>, IUnion
                {
                    public {{(readonlyValue ? "readonly " : "")}}object? Value {{value}}
                    [CompilerGenerated] public Choice(A value) => {{storage}} = value;
                    [CompilerGenerated] public Choice({{secondCase}} value) => {{storage}} = value;
                    {{extra}}
                }

                [Union]
                public readonly struct GenericChoice<T> : IUnion
                {
                    public object? Value { get; }
                    [CompilerGenerated] public GenericChoice(A value) => Value = value;
                    [CompilerGenerated] public GenericChoice(B value) => Value = value;
                }
            }
            """;
        var input = Compilation(source, assembly).WithReferences(references ?? References);
        if (foreignMarker != null)
            input = input.AddReferences(foreignMarker.WithAliases(["foreign"]));
        if (foreignMemberMarker != null)
            input = input.AddReferences(foreignMemberMarker.WithAliases(["foreignMember"]));
        return EmitContracts(input, referenceAssembly);
    }

    private static byte[] EmitContracts(string source, string assembly, bool referenceAssembly = false) =>
        EmitContracts(Compilation(source, assembly), referenceAssembly);

    private static byte[] EmitContracts(Compilation compilation, bool referenceAssembly)
    {
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream,
            options: referenceAssembly ? new EmitOptions(metadataOnly: true, includePrivateMembers: false) : null);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return stream.ToArray();
    }
}
