using Zendiator;
using Zendiator.DependencyInjection;

namespace UnionComparison;

[ZendiatorComposition("unionComparison")]
public sealed class App;

public union RequestChoice(SuccessRequest, FailureRequest);
public sealed record SuccessRequest(int Value) : IRequest<int>;
public readonly record struct FailureRequest(int Value) : IRequest<int>;

public union ResponseChoice(SuccessResponse, FailureResponse);
public readonly record struct SuccessResponse(int Value);
public sealed record FailureResponse(int Value);
public readonly record struct ResponseRequest(int Value, bool Succeeds) : IRequest<ResponseChoice>;

[Handler]
public sealed class SuccessHandler : IRequestHandler<SuccessRequest, int>
{
    public int Calls
    {
        get; private set;
    }

    public ValueTask<int> HandleAsync(SuccessRequest request, CancellationToken token)
    {
        Calls++;
        return ValueTask.FromResult(request.Value);
    }
}

[Handler]
public sealed class FailureHandler : IRequestHandler<FailureRequest, int>
{
    public int Calls
    {
        get; private set;
    }

    public ValueTask<int> HandleAsync(FailureRequest request, CancellationToken token)
    {
        Calls++;
        return ValueTask.FromResult(-request.Value);
    }
}

[Handler]
public sealed class ResponseHandler : IRequestHandler<ResponseRequest, ResponseChoice>
{
    public int Calls
    {
        get; private set;
    }
    internal Action<object?>? CaptureResponse
    {
        get; set;
    }

    public ValueTask<ResponseChoice> HandleAsync(ResponseRequest request, CancellationToken token)
    {
        Calls++;
        ResponseChoice response = request.Succeeds ? new SuccessResponse(request.Value) : new FailureResponse(-request.Value);
        CaptureResponse?.Invoke(response.Value);
        return ValueTask.FromResult(response);
    }
}
