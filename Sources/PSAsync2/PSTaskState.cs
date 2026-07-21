using System;
using System.Runtime.ExceptionServices;

namespace PSAsync2;

/// <summary>
/// <see cref="PSTask"/> / <see cref="PSTask{T}"/> と awaiter・ビルダーが共有する完了状態。
/// 完了前に登録された継続を保持し、完了時に発火する。
/// 値を返さない <see cref="PSTask"/> は <c>T</c> に <see cref="VoidResult"/> を据えて共有する。
/// </summary>
internal sealed class PSTaskState<T>
{
    private ExceptionDispatchInfo? _exception;

    private T? _result;

    private Action? _continuation;

    public bool IsCompleted { get; private set; }

    public void SetResult(
        T result)
    {
        this._result = result;
        this.Complete();
    }

    public void SetException(
        Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        this._exception = ExceptionDispatchInfo.Capture(exception);
        this.Complete();
    }

    /// <summary>
    /// 継続を登録する。既に完了していれば即座に実行する。
    /// </summary>
    public void OnCompleted(
        Action continuation)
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
    /// 例外があれば元のスタックトレースを保って再送出し、なければ結果を返す。
    /// 未完了の状態で呼び出すことは awaiter の契約違反であり、既定値を黙って返さず例外を投げる。
    /// </summary>
    public T GetResult()
    {
        if (!this.IsCompleted)
        {
            throw new InvalidOperationException(
                "非同期処理が完了する前に GetResult が呼び出されました。");
        }

        this._exception?.Throw();
        return this._result!;
    }

    private void Complete()
    {
        this.IsCompleted = true;

        var continuation = this._continuation;
        this._continuation = null;
        continuation?.Invoke();
    }
}
