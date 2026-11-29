using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using UnionComparison.Generated.App;
using Zendiator;
using Zendiator.DependencyInjection;

namespace UnionComparison;

[MemoryDiagnoser]
public class UnionBenchmarks
{
    private const int Input = 42;
    private readonly SuccessRequest _successRequest = new(Input);
    private readonly FailureRequest _failureRequest = new(Input);
    private ServiceProvider _provider = null!;
    private IServiceScope _scope = null!;
    private IZendiator _sender = null!;
    private SuccessHandler _successHandler = null!;
    private FailureHandler _failureHandler = null!;
    private ResponseHandler _responseHandler = null!;
    private RequestChoice _request;
    private ResponseRequest _responseRequest;
    private bool _succeeds;

    [Params("Success", "Failure")]
    public string Outcome { get; set; } = "Success";

    [GlobalSetup]
    public void Setup()
    {
        var runtime = Environment.Version;
        if (runtime != new Version(11, 0, 0))
            throw new InvalidOperationException($"Expected .NET 11.0.0, found .NET {runtime}.");

        _succeeds = Outcome == "Success";
        _request = CreateRequestChoice();
        _responseRequest = new ResponseRequest(Input, _succeeds);

        var services = new ServiceCollection();
        services.AddSingleton<SuccessHandler>();
        services.AddSingleton<FailureHandler>();
        services.AddSingleton<ResponseHandler>();
        services.AddZendiator<App>(static configuration =>
        {
            configuration.Handlers<SuccessRequest>(DispatchFamily.SendAsync, typeof(SuccessHandler));
            configuration.Handlers<FailureRequest>(DispatchFamily.SendAsync, typeof(FailureHandler));
            configuration.Handlers<ResponseRequest>(DispatchFamily.SendAsync, typeof(ResponseHandler));
            configuration.RequestUnion<RequestChoice>();
        });

        _provider = services.BuildServiceProvider(validateScopes: true);
        _scope = _provider.CreateScope();
        _sender = _scope.ServiceProvider.GetRequiredService<IZendiator>();
        _successHandler = _provider.GetRequiredService<SuccessHandler>();
        _failureHandler = _provider.GetRequiredService<FailureHandler>();
        _responseHandler = _provider.GetRequiredService<ResponseHandler>();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _scope.Dispose();
        _provider.Dispose();
    }

    [Benchmark]
    public ValueTask<int> DirectRequest() => _succeeds
        ? _sender.SendAsync(_successRequest)
        : _sender.SendAsync(_failureRequest);

    [Benchmark]
    public ValueTask<int> ManualRequest() => _request.Value switch
    {
        SuccessRequest request => _sender.SendAsync(request),
        FailureRequest request => _sender.SendAsync(request),
        _ => throw new InvalidOperationException("The request union has no case.")
    };

    [Benchmark]
    public ValueTask<int> GeneratedRequest() => _sender.SendAsync(_request);

    [Benchmark]
    public ValueTask<ResponseChoice> DirectResponse() => _responseHandler.HandleAsync(_responseRequest, default);

    [Benchmark]
    public ValueTask<ResponseChoice> DispatchedResponse() => _sender.SendAsync(_responseRequest);

    internal static void Preflight()
    {
        foreach (var outcome in new[] { "Success", "Failure" })
        {
            var benchmark = new UnionBenchmarks { Outcome = outcome };
            benchmark.Setup();
            try
            {
                benchmark.Verify();
            }
            finally
            {
                benchmark.Cleanup();
            }
        }
    }

    private RequestChoice CreateRequestChoice() => _succeeds ? _successRequest : _failureRequest;

    private (int Success, int Failure, int Response) Calls =>
        (_successHandler.Calls, _failureHandler.Calls, _responseHandler.Calls);

    private void Verify()
    {
        var requestCase = _request.Value;
        var requestCaseIsCorrect = _succeeds
            ? ReferenceEquals(requestCase, _successRequest)
            : requestCase is FailureRequest { Value: Input } && !ReferenceEquals(requestCase, CreateRequestChoice().Value);
        if (!requestCaseIsCorrect || !ReferenceEquals(requestCase, _request.Value))
            throw new InvalidOperationException($"Unexpected request union storage for {Outcome}.");

        VerifyRequest(nameof(DirectRequest), DirectRequest);
        VerifyRequest(nameof(ManualRequest), ManualRequest);
        VerifyRequest(nameof(GeneratedRequest), GeneratedRequest);
        object? handlerCase = null;
        _responseHandler.CaptureResponse = value => handlerCase = value;
        VerifyResponse(nameof(DirectResponse), DirectResponse);
        VerifyResponse(nameof(DispatchedResponse), DispatchedResponse);

        var requestStorage = _succeeds ? "the original request reference" : "a struct boxed during setup";
        var responseStorage = _succeeds ? "boxes the response struct" : "creates the response reference";
        Console.WriteLine($"Preflight {Outcome}: all five routes passed. The request union holds {requestStorage}. The handler {responseStorage}, and both response routes preserve that instance.");

        void VerifyRequest(string method, Func<ValueTask<int>> run)
        {
            var (success, failure, response) = Calls;
            var expectedCalls = _succeeds ? (success + 1, failure, response) : (success, failure + 1, response);
            var value = run().GetAwaiter().GetResult();
            if (value != (_succeeds ? Input : -Input) || Calls != expectedCalls)
                throw new InvalidOperationException($"Unexpected result or handler calls for {method} ({Outcome}).");
        }

        void VerifyResponse(string method, Func<ValueTask<ResponseChoice>> run)
        {
            handlerCase = null;
            var (success, failure, response) = Calls;
            var value = run().GetAwaiter().GetResult().Value;
            var matches = _succeeds ? value is SuccessResponse { Value: Input } : value is FailureResponse { Value: -Input };
            if (!matches || Calls != (success, failure, response + 1))
                throw new InvalidOperationException($"Unexpected result or handler calls for {method} ({Outcome}).");
            if (!ReferenceEquals(value, handlerCase))
                throw new InvalidOperationException($"Response storage changed during {method} ({Outcome}).");
        }
    }
}
