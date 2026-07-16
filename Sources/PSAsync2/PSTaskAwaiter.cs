using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

public readonly struct PSTaskAwaiter :
    ICriticalNotifyCompletion
{
    public bool IsCompleted { get; }

    /// <inheritdoc />
    void INotifyCompletion.OnCompleted(Action continuation)
    {
    }

    /// <inheritdoc />
    void ICriticalNotifyCompletion.UnsafeOnCompleted(Action continuation)
    {
    }

    public void GetResult()
    {
    }
}
