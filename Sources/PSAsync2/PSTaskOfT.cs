using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

[AsyncMethodBuilder(typeof(AsyncPSTaskMethodBuilder<>))]
public readonly struct PSTask<T>
{
    private readonly PSTaskState<T> _state;

    internal PSTask(PSTaskState<T> state)
    {
        this._state = state;
    }

    internal PSTaskState<T> State => this._state;

    public bool IsCompleted => this._state?.IsCompleted ?? true;

    public PSTaskAwaiter<T> GetAwaiter()
    {
        return new(this._state);
    }

    internal void SetResult(T result)
    {
        this._state?.SetResult(result);
    }

    internal void SetException(Exception exception)
    {
        this._state?.SetException(exception);
    }
}
