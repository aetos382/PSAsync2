using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

public readonly struct PSTaskAwaiter :
    ICriticalNotifyCompletion
{
    private readonly PSTaskState _state;

    internal PSTaskAwaiter(PSTaskState state)
    {
        this._state = state;
    }

    public bool IsCompleted => this._state?.IsCompleted ?? true;

    /// <inheritdoc />
    void INotifyCompletion.OnCompleted(Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        this._state.OnCompleted(continuation);
    }

    /// <inheritdoc />
    void ICriticalNotifyCompletion.UnsafeOnCompleted(Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        this._state.OnCompleted(continuation);
    }

    public void GetResult()
    {
        this._state?.ThrowIfFaulted();
    }
}
