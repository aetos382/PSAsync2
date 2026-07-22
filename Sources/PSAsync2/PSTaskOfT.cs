using System;
using System.Runtime.CompilerServices;

using JetBrains.Annotations;

namespace PSAsync2;

#pragma warning disable CA1815

[AsyncMethodBuilder(typeof(PSTaskMethodBuilder<>))]
public readonly struct PSTask<T>
{
    internal PSTask(
        PSTaskState<T> state)
    {
        ArgumentNullException.ThrowIfNull(state);

        this.State = state;
    }

    internal PSTaskState<T> State { get; }

    [PublicAPI]
    public bool IsCompleted => this.State.IsCompleted;

    public PSTaskAwaiter<T> GetAwaiter()
    {
        return new(this.State);
    }

    internal void SetResult(T result)
    {
        this.State.SetResult(result);
    }

    internal void SetException(Exception exception)
    {
        this.State.SetException(exception);
    }
}
