using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

public readonly struct PSTaskAwaiter<T> :
    ICriticalNotifyCompletion
{
    private readonly PSTaskState<T> _state;

    internal PSTaskAwaiter(PSTaskState<T> state)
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

    public T GetResult()
    {
        return this._state is null ? default! : this._state.GetResult();
    }
}
