using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

#pragma warning disable CA1815, CA1822

// ReSharper disable UnusedMember.Global
public readonly struct AsyncPSTaskMethodBuilder<T>
{
#pragma warning disable CA1000
    public static AsyncPSTaskMethodBuilder<T> Create()
    {
        return new()
        {
            Task = new PSTask<T>(new PSTaskState<T>())
        };
    }
#pragma warning restore

    public void Start<TStateMachine>(ref TStateMachine stateMachine)
        where TStateMachine : IAsyncStateMachine
    {
        ArgumentNullException.ThrowIfNull(stateMachine);

        stateMachine.MoveNext();
    }

    public void SetStateMachine(IAsyncStateMachine stateMachine)
    {
        ArgumentNullException.ThrowIfNull(stateMachine);
    }

    // ReSharper disable once MemberCanBePrivate.Global
    public PSTask<T> Task { get; private init; }

    public void SetResult(T result)
    {
        this.Task.SetResult(result);
    }

    public void SetException(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        this.Task.SetException(ex);
    }

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion
        where TStateMachine : IAsyncStateMachine
    {
        var pump = PSTaskPump.Current;
        Action moveNext = stateMachine.MoveNext;
        awaiter.OnCompleted(PSTaskContinuation.Wrap(pump, moveNext));
    }

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion
        where TStateMachine : IAsyncStateMachine
    {
        var pump = PSTaskPump.Current;
        Action moveNext = stateMachine.MoveNext;
        awaiter.UnsafeOnCompleted(PSTaskContinuation.Wrap(pump, moveNext));
    }
}
