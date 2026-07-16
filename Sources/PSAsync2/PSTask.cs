using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

[AsyncMethodBuilder(typeof(AsyncPSTaskMethodBuilder))]
public readonly struct PSTask
{
    private readonly PSTaskState _state;

    internal PSTask(PSTaskState state)
    {
        this._state = state;
    }

    internal PSTaskState State => this._state;

    public bool IsCompleted => this._state?.IsCompleted ?? true;

    public PSTaskAwaiter GetAwaiter()
    {
        return new(this._state);
    }

    internal void SetCompleted()
    {
        this._state?.SetCompleted();
    }

    internal void SetException(Exception exception)
    {
        this._state?.SetException(exception);
    }
}
