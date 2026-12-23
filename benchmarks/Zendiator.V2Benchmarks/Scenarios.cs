using System.Runtime.CompilerServices;
using Zendiator;

namespace Probes;

public sealed class Plain;
public sealed class Wrapped;
public sealed class Hooked;
public sealed class Measured;
public sealed class Baseline;

public readonly record struct Request(int Value) : IRequest<int>;

[Handler]
public sealed class Suspend : IRequestHandler<Request, int>
{
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> HandleAsync(Request request, CancellationToken token)
    {
        await Task.Yield();
        return request.Value + 1;
    }
}

[Middleware]
public sealed class Hook
{
    public ValueTask<Request> BeforeAsync(Request request, CancellationToken token) => new(new Request(request.Value + 1));
    public ValueTask<int> AfterAsync(Request request, int result, CancellationToken token) => new(result + 1);
}

public sealed class Wrapper : IMiddleware<Request, int>
{
    public ValueTask<int> InvokeAsync<TNext>(Request request, TNext next, CancellationToken token)
        where TNext : struct, IContinuation<Request, int> => next.InvokeAsync(new(request.Value + 2), token);
}

public sealed record Rejected(int Reason);
public readonly record struct ValueError(int Reason);
public sealed record Success(int Value);
public union Result(Success, Rejected, ValueError);

public readonly record struct Validation(int Input) : IRequest<Result>;

[Union]
public readonly struct InlineResult : IUnion
{
    private readonly Success? _success;
    private readonly ValueError? _failure;

    public InlineResult(Success success) => _success = success;
    public InlineResult(ValueError failure) => _failure = failure;

    public object? Value => (object?)_success ?? _failure;
    public bool HasValue => _success != null || _failure.HasValue;

    public bool TryGetValue(out ValueError value)
    {
        value = _failure.GetValueOrDefault();
        return _failure.HasValue;
    }

    public bool TryGetValue([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Success? value)
    {
        value = _success;
        return value != null;
    }
}

public readonly record struct ValidateInline(int Input) : IRequest<InlineResult>;

[Handler]
public sealed class InlineHandler : IRequestHandler<ValidateInline, InlineResult>
{
    public ValueTask<InlineResult> HandleAsync(ValidateInline request, CancellationToken token) =>
        throw new InvalidOperationException("Short-circuit was bypassed.");
}

[Middleware]
public sealed class InlineCheck
{
    public static ValueError? Before(in ValidateInline request) => request.Input > 0 ? new(request.Input) : null;
}

[Handler]
public sealed class ValidateHandler : IRequestHandler<Validation, Result>
{
    public ValueTask<Result> HandleAsync(Validation request, CancellationToken token) =>
        throw new InvalidOperationException("Short-circuit was bypassed.");
}

[Middleware]
public sealed class Check
{
    private static readonly Rejected Negative = new(-1);
    public static Rejected? Before(in Validation request) => request.Input < 0 ? Negative : null;
}

[Middleware]
public sealed class CheckValue
{
    public static ValueError? Before(in Validation request) => request.Input >= 0 ? new(request.Input) : null;
}
