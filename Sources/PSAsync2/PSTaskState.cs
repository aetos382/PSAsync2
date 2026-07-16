using System;
using System.Runtime.ExceptionServices;

namespace PSAsync2;

/// <summary>
/// <see cref="PSTask"/> と awaiter・ビルダーが共有する完了状態。
/// 完了前に登録された継続を保持し、完了時に発火する。
/// </summary>
internal sealed class PSTaskState
{
    private ExceptionDispatchInfo? _exception;

    private Action? _continuation;

    public bool IsCompleted { get; private set; }

    public void SetCompleted()
    {
        this.Complete();
    }

    public void SetException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        this._exception = ExceptionDispatchInfo.Capture(exception);
        this.Complete();
    }

    /// <summary>
    /// 継続を登録する。既に完了していれば即座に実行する。
    /// </summary>
    public void OnCompleted(Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        if (this.IsCompleted)
        {
            continuation();
            return;
        }

        this._continuation = continuation;
    }

    /// <summary>
    /// 完了済みであることを前提に、例外があれば元のスタックトレースを保って再送出する。
    /// </summary>
    public void ThrowIfFaulted()
    {
        this._exception?.Throw();
    }

    private void Complete()
    {
        this.IsCompleted = true;

        var continuation = this._continuation;
        this._continuation = null;
        continuation?.Invoke();
    }
}

/// <summary>
/// 値を返す非同期メソッド用の完了状態。
/// </summary>
internal sealed class PSTaskState<T>
{
    private ExceptionDispatchInfo? _exception;

    private T _result = default!;

    private Action? _continuation;

    public bool IsCompleted { get; private set; }

    public void SetResult(T result)
    {
        this._result = result;
        this.Complete();
    }

    public void SetException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        this._exception = ExceptionDispatchInfo.Capture(exception);
        this.Complete();
    }

    public void OnCompleted(Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        if (this.IsCompleted)
        {
            continuation();
            return;
        }

        this._continuation = continuation;
    }

    public T GetResult()
    {
        this._exception?.Throw();
        return this._result;
    }

    private void Complete()
    {
        this.IsCompleted = true;

        var continuation = this._continuation;
        this._continuation = null;
        continuation?.Invoke();
    }
}
