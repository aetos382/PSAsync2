using System;
using System.Runtime.CompilerServices;

using JetBrains.Annotations;

namespace PSAsync2;

#pragma warning disable CA1815, CA1822

public readonly struct PSTaskMethodBuilder
{
    [PublicAPI]
    public static PSTaskMethodBuilder Create()
    {
        return new()
        {
            Task = new PSTask(new PSTaskState<VoidResult>())
        };
    }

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
    public PSTask Task { get; private init; }

    [PublicAPI]
    public void SetResult()
    {
        this.Task.SetCompleted();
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
