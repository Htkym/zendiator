using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Zendiator;

namespace Probes21;

public sealed class Hot;
public sealed class Fresh;
public sealed class Streams;
public readonly record struct Read(int Value) : IRequest<int>;

[Handler]
public class Reader : IRequestHandler<Read, int>
{
    public ValueTask<int> HandleAsync(Read request, CancellationToken token) => new(request.Value + 1);
}

[Middleware]
public class Hook
{
    public static int Exits;
    public ValueTask<Read> BeforeAsync(Read request) => new(new Read(request.Value + 1));
    public int After(Read request, int result) => result + 1;
    public void Finally(Read request, Exception? error) => Exits++;
}

[Handler(Lifetime = ServiceLifetime.Scoped)]
public sealed class ScopedReader : Reader;

[Middleware(Lifetime = ServiceLifetime.Scoped)]
public sealed class First : Hook;

[Middleware(Lifetime = ServiceLifetime.Scoped)]
public sealed class Second : Hook;

[Middleware(Lifetime = ServiceLifetime.Scoped)]
public sealed class Third : Hook;

public readonly record struct Page(int Count, bool Yield) : IStreamRequest<int>;

[Handler]
public sealed class Rows : IStreamHandler<Page, int>
{
    public async IAsyncEnumerable<int> Handle(Page request, [EnumeratorCancellation] CancellationToken token)
    {
        for (var i = 0; i < request.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (request.Yield)
                await Task.Yield();
            yield return i;
        }
    }
}

[Middleware]
public sealed class Increment
{
    public int Map(Page request, int item) => item + 1;
}

public readonly record struct Left(int Value) : ISyncRequest<int>;
public readonly record struct Right(int Value) : ISyncRequest<int>;

[Union]
public readonly struct Inline : IUnion
{
    private readonly int _tag;
    private readonly int _value;
    public Inline(Left left) => (_tag, _value) = (1, left.Value);
    public Inline(Right right) => (_tag, _value) = (2, right.Value);
    public bool HasValue => _tag != 0;
    public object? Value
    {
        [CompilerGenerated]
        get => _tag switch
        {
            1 => new Left(_value),
            2 => new Right(_value),
            _ => null
        };
    }
    public bool TryGetValue(out Left left)
    {
        left = new(_value);
        return _tag == 1;
    }
    public bool TryGetValue(out Right right)
    {
        right = new(_value);
        return _tag == 2;
    }
}

[Handler]
public sealed class Both : ISyncRequestHandler<Left, int>, ISyncRequestHandler<Right, int>
{
    public int Handle(Left request, CancellationToken token) => request.Value;
    public int Handle(Right request, CancellationToken token) => -request.Value;
}
