using System.Runtime.CompilerServices;

namespace Zendiator.PubSub;

/// <summary>Await a publication once, or convert it to a ValueTask before consuming it.</summary>
public readonly struct PublishOperation : ICriticalNotifyCompletion
{
    private readonly ValueTask _completion;
    private readonly bool _needsCompletion;

    internal PublishOperation(ValueTask completion)
    {
        _completion = completion;
        _needsCompletion = completion != default;
    }

    public bool IsCompleted => _completion.IsCompleted;
    public bool IsCompletedSuccessfully => _completion.IsCompletedSuccessfully;
    public bool IsCanceled => _completion.IsCanceled;
    public bool IsFaulted => _completion.IsFaulted;
    public PublishOperation GetAwaiter() => this;
    public ConfiguredValueTaskAwaitable ConfigureAwait(bool continueOnCapturedContext) =>
        _completion.ConfigureAwait(continueOnCapturedContext);
    public Task AsTask() => _completion.AsTask();
    public ValueTask Preserve() => _completion.Preserve();
    public static implicit operator ValueTask(PublishOperation operation) => operation._completion;

    public void OnCompleted(Action continuation) => _completion.GetAwaiter().OnCompleted(continuation);
    public void UnsafeOnCompleted(Action continuation) => _completion.GetAwaiter().UnsafeOnCompleted(continuation);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GetResult()
    {
        if (_needsCompletion)
            Consume(_completion);
    }

#if NET10_0
    [MethodImpl(MethodImplOptions.NoInlining)]
#endif
    private static void Consume(ValueTask completion) => completion.GetAwaiter().GetResult();
}
