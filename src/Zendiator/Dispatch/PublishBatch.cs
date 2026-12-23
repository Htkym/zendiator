using System.Buffers;
using System.Runtime.CompilerServices;

namespace Zendiator;

public struct PublishBatch(int capacity)
{
    private ValueTask[]? _pending;
    private List<Exception>? _errors;
    private int _count;

    public void Add(ValueTask operation)
    {
        if (operation.IsCompletedSuccessfully)
        {
            operation.GetAwaiter().GetResult();
            return;
        }
        (_pending ??= ArrayPool<ValueTask>.Shared.Rent(capacity))[_count++] = operation;
    }

    public void Fail(Exception error) => (_errors ??= []).Add(error);

    public readonly ValueTask CompleteAsync() => _pending is null
        ? _errors is null ? default : ValueTask.FromException(new AggregateException(_errors))
        : WaitAsync(_pending, _count, _errors);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private static async ValueTask WaitAsync(ValueTask[] pending, int count, List<Exception>? errors)
    {
        try
        {
            for (var i = 0; i < count; i++)
            {
                try
                {
                    await pending[i].ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    (errors ??= []).Add(error);
                }
            }
        }
        finally
        {
            ArrayPool<ValueTask>.Shared.Return(pending, clearArray: true);
        }
        if (errors is not null)
            throw new AggregateException(errors);
    }
}
