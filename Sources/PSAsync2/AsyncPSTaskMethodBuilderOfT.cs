using System;
using System.Runtime.CompilerServices;

namespace PSAsync2;

public struct AsyncPSTaskMethodBuilder<T>
{
    private PSTask<T> _task;

    public static AsyncPSTaskMethodBuilder<T> Create()
    {
        return new()
        {
            _task = new PSTask<T>(new PSTaskState<T>()),
        };
    }

    public void Start<TStateMachine>(ref TStateMachine stateMachine)
        where TStateMachine : IAsyncStateMachine
    {
        stateMachine.MoveNext();
    }

    public readonly void SetStateMachine(IAsyncStateMachine stateMachine)
    {
        ArgumentNullException.ThrowIfNull(stateMachine);
    }

    public PSTask<T> Task => this._task;

    public void SetResult(T result)
    {
        this._task.SetResult(result);
    }

    public void SetException(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        this._task.SetException(ex);
    }

    public readonly void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion
        where TStateMachine : IAsyncStateMachine
    {
        var pump = PSTaskPump.Current;
        Action moveNext = stateMachine.MoveNext;
        awaiter.OnCompleted(PSTaskContinuation.Wrap(pump, moveNext));
    }

    public readonly void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion
        where TStateMachine : IAsyncStateMachine
    {
        var pump = PSTaskPump.Current;
        Action moveNext = stateMachine.MoveNext;
        awaiter.UnsafeOnCompleted(PSTaskContinuation.Wrap(pump, moveNext));
    }
}
