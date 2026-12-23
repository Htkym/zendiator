using GettingStarted.Generated.App;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.CompilerServices;
using Zendiator;

namespace GettingStarted;

public static class Program
{
    public static async Task Main()
    {
        var services = new ServiceCollection();
        services.AddZendiator<App>(configuration =>
        {
            configuration.AddHandler<AddNumbersHandler>();
            configuration.AddHandler<GreetHandler>();
            configuration.AddHandler<ReadNumbersHandler>();
        });

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IZendiator>();

        var sum = mediator.Send(new AddNumbers(20, 22));
        var greeting = await mediator.SendAsync(new Greet(" Ada "));
        var numbers = new List<int>();
        await foreach (var number in mediator.StreamAsync(new ReadNumbers(6)))
            numbers.Add(number);

        Console.WriteLine($"Send: {sum}");
        Console.WriteLine($"SendAsync: {greeting}");
        Console.WriteLine($"StreamAsync: {string.Join(", ", numbers)}");
    }
}

[ZendiatorComposition("gettingStarted")]
public sealed class App;

public sealed record AddNumbers(int Left, int Right) : ISyncRequest<int>;

[Handler]
public sealed class AddNumbersHandler : ISyncRequestHandler<AddNumbers, int>
{
    public int Handle(AddNumbers request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return request.Left + request.Right;
    }
}

[UseMiddleware<TrimName>]
[UseMiddleware<AddExclamation>]
public sealed record Greet(string Name) : IRequest<string>;

[Handler]
public sealed class GreetHandler : IRequestHandler<Greet, string>
{
    public ValueTask<string> HandleAsync(Greet request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new($"Hello, {request.Name}");
    }
}

[Middleware]
public sealed class TrimName
{
    public Greet Before(Greet request, CancellationToken token) => request with { Name = request.Name.Trim() };
}

[Middleware]
public sealed class AddExclamation
{
    public string After(Greet request, string response, CancellationToken token) => response + "!";
}

[UseMiddleware<KeepAtMostForty>]
[UseMiddleware<TimesTen>]
[UseMiddleware<KeepEven>]
public sealed record ReadNumbers(int Count) : IStreamRequest<int>;

[Handler]
public sealed class ReadNumbersHandler : IStreamHandler<ReadNumbers, int>
{
    public async IAsyncEnumerable<int> Handle(ReadNumbers request,
        [EnumeratorCancellation] CancellationToken token)
    {
        await Task.Yield();
        for (var index = 0; index < request.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            yield return index + 1;
        }
    }
}

[Middleware]
public sealed class KeepEven
{
    public bool Accept(ReadNumbers request, int item, CancellationToken token) => item % 2 == 0;
}

[Middleware]
public sealed class TimesTen
{
    public int Map(ReadNumbers request, int item, CancellationToken token) => item * 10;
}

[Middleware]
public sealed class KeepAtMostForty
{
    public bool Accept(ReadNumbers request, int item, CancellationToken token) => item <= 40;
}
