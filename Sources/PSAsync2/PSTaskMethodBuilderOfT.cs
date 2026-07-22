using System;
using System.Runtime.CompilerServices;

using JetBrains.Annotations;

namespace PSAsync2;

#pragma warning disable CA1815, CA1822

public readonly struct PSTaskMethodBuilder<T>
{
#pragma warning disable CA1000
    [PublicAPI]
    public static PSTaskMethodBuilder<T> Create()
    {
        return new()
        {
            Task = new PSTask<T>(new PSTaskState<T>())
        };
    }
#pragma warning restore

    [PublicAPI]
    public void Start<TStateMachine>(ref TStateMachine stateMachine)
        where TStateMachine : IAsyncStateMachine
    {
        ArgumentNullException.ThrowIfNull(stateMachine);

        stateMachine.MoveNext();
    }

    [PublicAPI]
    public void SetStateMachine(IAsyncStateMachine stateMachine)
    {
        ArgumentNullException.ThrowIfNull(stateMachine);
    }

    [PublicAPI]
    public PSTask<T> Task { get; private init; }

    [PublicAPI]
    public void SetResult(T result)
    {
        this.Task.SetResult(result);
    }

    [PublicAPI]
    public void SetException(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        this.Task.SetException(ex);
    }

    [PublicAPI]
    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion
        where TStateMachine : IAsyncStateMachine
    {
        var pump = PSTaskPump.Current;
        Action moveNext = stateMachine.MoveNext;
        awaiter.OnCompleted(PSTaskContinuation.Wrap(pump, moveNext));
    }

    [PublicAPI]
    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion
        where TStateMachine : IAsyncStateMachine
    {
        var pump = PSTaskPump.Current;
        Action moveNext = stateMachine.MoveNext;
        awaiter.UnsafeOnCompleted(PSTaskContinuation.Wrap(pump, moveNext));
    }
}
