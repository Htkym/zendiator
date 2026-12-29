using Microsoft.CodeAnalysis;
using Xunit;

namespace Zendiator.Generator.Tests;

public sealed partial class GeneratorTests
{
    [Fact]
    public void Merely_referencing_PubSub_does_not_change_the_generated_mediator()
    {
        var source = SyncCompilation(Imports + TypedRoute + "public sealed record Event : INotification;\n" + Configure(), "UnusedTopics");
        var package = Assert.Single(source.References, reference => reference.Display == typeof(PubSub.IPublisher<>).Assembly.Location);
        Assert.Equal(Sources(Compile(source.RemoveReferences(package))), Sources(Compile(source)));
    }

    [Fact]
    public void A_constructor_cycle_cannot_reenter_the_fused_factory()
    {
        var source = SyncCompilation(Imports + TypedRoute.Replace("class Receiver", "class Receiver(Gate gate)") + """
            public sealed class Gate(Receiver receiver)
            {
                public void Before(Message request) { }
            }
            """ + Configure("c.UseMiddleware<Gate>();"), "Cycle");
        var result = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken).GetRunResult();
        Assert.Contains(result.Diagnostics, d => d.Id == "ZEN2000" && d.GetMessage().Contains("Circular scoped dependency"));
    }

    [Fact]
    public void Shared_before_and_static_cascade_unwrap_the_response()
    {
        var source = SyncCompilation(Imports + """
            public sealed record Event : INotification;
            public sealed record Command : ISyncRequest<int>
            {
                [Handler] public static Cascaded<int, Event> Handle(Command request) => new(42, new());
            }
            public sealed class Gate
            {
                public void Before(Command request) { }
            }
            """ + Configure("c.UseMiddleware<Gate>();"), "Cascade");
        Compile(source);
    }

    [Theory]
    [InlineData("TryAddSingleton", "TryAddScoped", true)]
    [InlineData("TryAddSingleton", "AddScoped", false)]
    [InlineData("TryAddScoped", "TryAddSingleton", false)]
    [InlineData("AddTransient", "TryAddSingleton", false)]
    [InlineData("TryAddTransient", "AddSingleton", true)]
    public void TryAdd_respects_prior_registrations_and_reports_the_effective_singleton(string first, string second, bool captive)
    {
        var input = SyncCompilation("using Microsoft.Extensions.DependencyInjection.Extensions;\n" + Imports +
            TypedRoute.Replace("class Receiver", "class Receiver(Db db)") + $$"""
            public sealed class Db;
            public static class Host
            {
                public static void Add(IServiceCollection services)
                {
                    services.TryAddScoped(typeof(Db));
                    services.{{first}}<Receiver>();
                    services.{{second}}<Receiver>();
                    services.AddZendiator(c => c.AddHandler<Receiver>());
                }
            }
            """, "TryAddLifetime");
        var result = SyncDriver().RunGenerators(input, TestContext.Current.CancellationToken).GetRunResult();
        if (!captive)
            Assert.Empty(result.Diagnostics);
        else
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal("ZEN2016", diagnostic.Id);
            Assert.Contains("Singleton<Receiver>", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        }
    }

    [Theory]
    [InlineData("Scoped", "Singleton", true)]
    [InlineData("Singleton", "Scoped", false)]
    public void Audits_the_receiver_lifetime_selected_by_DI(string attribute, string registered, bool captive)
    {
        var input = SyncCompilation(Imports + $$"""
            public sealed class Db;
            public sealed record Request : IRequest<int>;
            [Handler(Lifetime = ServiceLifetime.{{attribute}})]
            public sealed class Handler(Db db) : IRequestHandler<Request, int>
            {
                public ValueTask<int> HandleAsync(Request request, CancellationToken token) => new(db.GetHashCode());
            }
            public static class Host
            {
                public static void Add(IServiceCollection services)
                {
                    services.AddScoped<Db>();
                    services.Add{{registered}}<Handler>();
                    services.AddZendiator(c => c.AddHandler<Handler>());
                }
            }
            """, "EffectiveLifetime");
        var driver = SyncDriver().RunGenerators(input, TestContext.Current.CancellationToken);
        Assert.Equal(captive ? ["ZEN2016"] : Array.Empty<string>(), driver.GetRunResult().Diagnostics.Select(d => d.Id));
    }

    [Theory]
    [InlineData(true, false, false, "ZEN2015")]
    [InlineData(false, false, false, null)]
    [InlineData(true, true, false, null)]
    [InlineData(false, true, true, "ZEN2016")]
    public void Audits_known_scoped_dependencies_across_subscriber_branches(bool parallel, bool safe, bool singleton, string? id)
    {
        var code = Imports + $$"""
            {{(safe ? "[ThreadSafeScoped]" : "")}}
            public sealed class Connection;
            public sealed class Repository(Connection db)
            {
                public Connection Db => db;
            }
            public sealed record Note : INotification;
            {{(singleton ? "[Handler(Lifetime = ServiceLifetime.Singleton)]" : "[Handler]")}}
            public sealed class First(Repository repo) : INotificationHandler<Note>
            {
                public ValueTask HandleAsync(Note message, CancellationToken token) => default;
            }
            [Handler]
            public sealed class Second(Connection db) : INotificationHandler<Note>
            {
                public ValueTask HandleAsync(Note message, CancellationToken token) => default;
            }
            public static class Setup
            {
                public static void Add(IServiceCollection services)
                {
                    services.AddScoped<Connection>();
                    services.AddTransient<Repository>();
                    services.AddZendiator(c => c.PublishStrategy = PublishStrategy.{{(parallel ? "ParallelWhenAll" : "SequentialStopOnFirstError")}});
                }
            }
            """;
        var input = SyncCompilation(code, "Audit");
        var driver = id == "ZEN2016" ? SyncDriver().RunGenerators(input, TestContext.Current.CancellationToken) : Compile(input);
        var diagnostics = driver.GetRunResult().Diagnostics;
        if (id == null)
            Assert.Empty(diagnostics);
        else
        {
            var issue = Assert.Single(diagnostics);
            Assert.Equal(id, issue.Id);
            Assert.Equal(singleton ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning, issue.Severity);
            Assert.Contains("Connection", issue.GetMessage());
            Assert.Equal(singleton ? "First" : "Second", issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        }
    }

    [Theory]
    [InlineData("public sealed record Unknown;", "Unknown")]
    [InlineData("[GenerateRequestJsonPolymorphism] public abstract record Entry; public sealed record Saved : Entry;", "Saved")]
    public void A_synchronous_cascade_requires_a_synchronous_destination(string declaration, string message)
    {
        var source = SyncCompilation(Imports + $$"""
            {{declaration}}
            public sealed record Command : ISyncRequest<int>
            {
                [Handler]
                public static Cascaded<int, {{message}}> Handle(Command request) => default;
            }
            """ + Configure(), "Rejected");
        var driver = SyncDriver().RunGenerators(source, TestContext.Current.CancellationToken);
        var issue = Assert.Single(driver.GetRunResult().Diagnostics);
        Assert.Equal("ZEN2000", issue.Id);
        Assert.Contains(message, issue.GetMessage());
    }
}
