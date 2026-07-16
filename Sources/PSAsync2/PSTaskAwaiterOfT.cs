using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

public readonly struct PSTaskAwaiter<T> :
    ICriticalNotifyCompletion
{
    public bool IsCompleted { get; }

    /// <inheritdoc />
    void INotifyCompletion.OnCompleted(Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
    }

    /// <inheritdoc />
    void ICriticalNotifyCompletion.UnsafeOnCompleted(Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
    }

    public T GetResult()
    {
        return default;
    }
}
