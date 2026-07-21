using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

#pragma warning disable CA1815

[AsyncMethodBuilder(typeof(AsyncPSTaskMethodBuilder))]
public readonly struct PSTask
{
    internal PSTask(
        PSTaskState<VoidResult> state)
    {
        ArgumentNullException.ThrowIfNull(state);

        this.State = state;
    }

    internal PSTaskState<VoidResult> State { get; }

    public bool IsCompleted => this.State.IsCompleted;

    public PSTaskAwaiter GetAwaiter()
    {
        return new(this.State);
    }

    internal void SetCompleted()
    {
        this.State.SetResult(default);
    }

    internal void SetException(Exception exception)
    {
        this.State.SetException(exception);
    }
}
