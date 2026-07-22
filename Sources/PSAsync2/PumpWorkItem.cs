using System;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2;

/// <summary>
/// <see cref="PSTaskPump.PostAsync(Action, CancellationToken)"/> でキューに積まれる作業単位。
/// メインスレッド (ポンプスレッド) で <see cref="Invoke"/> が実行され、その完了・例外・キャンセルが
/// <see cref="Task"/> を通じて投入元のワーカースレッドへ伝わる。
/// </summary>
/// <remarks>
/// <para>
/// 投げっぱなしの継続 (<see cref="PSTaskPump.Post(Action)"/>) と違い、こちらは「完了を待っている人」が
/// いる。よってポンプ破棄・キャンセル時に未実行のまま握り潰すとワーカーが永遠に待ち続けて hang する。
/// <see cref="Cancel"/> で残務を <see cref="OperationCanceledException"/> により叩き起こすのはこのためである。
/// </para>
/// <para>
/// 完了通知はワーカースレッドからの <c>await</c> をまたぐクロススレッド境界を持つため、
/// <see cref="PSTaskState{T}"/> ではなくスレッドセーフな <see cref="TaskCompletionSource{TResult}"/> を使う。
/// 非ジェネリックの <c>TaskCompletionSource</c> は net481 / netstandard2.0 に無いため、
/// <see cref="VoidResult"/> を結果型に据える。
/// </para>
/// </remarks>
internal sealed class PumpWorkItem
{
    private readonly Action _action;

    private readonly TaskCompletionSource<VoidResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly CancellationTokenRegistration _registration;

    /// <param name="action">メインスレッドで実行する作業。</param>
    /// <param name="cancellationToken">
    /// この作業をキャンセルするトークン。シグナルされると、実行前でも待機中のワーカーを叩き起こす。
    /// </param>
    public PumpWorkItem(
        Action action,
        CancellationToken cancellationToken)
    {
        this._action = action;

        if (cancellationToken.CanBeCanceled)
        {
#if NET

            this._registration = cancellationToken.UnsafeRegister(
                static (state, token) => ((PumpWorkItem)state!)._completion.TrySetCanceled(token),
                this);

#else

            this._registration = cancellationToken.Register(
                state => ((PumpWorkItem)state)._completion.TrySetCanceled(cancellationToken),
                this);
#endif
        }
    }

    /// <summary>
    /// 作業の完了を表すタスク。投入元のワーカースレッドがこれを <c>await</c> する。
    /// </summary>
    public Task Task => this._completion.Task;

    /// <summary>
    /// メインスレッド (ポンプスレッド) で作業を実行し、その結果を <see cref="Task"/> に反映する。
    /// </summary>
    public void Invoke()
    {
        // 実行前に既にキャンセル (ポンプ破棄・トークン発火) 済みなら、作業は行わない。
        if (this._completion.Task.IsCompleted)
        {
            return;
        }

        try
        {
            this._action();
            this._completion.TrySetResult(default);
        }
        catch (OperationCanceledException ex)
        {
            this._completion.TrySetCanceled(ex.CancellationToken);
        }
#pragma warning disable CA1031
        catch (Exception ex)
        {
            // ユーザーの出力アクションが投げた任意の例外を await 元へ橋渡しするのが役割。
            this._completion.TrySetException(ex);
        }
#pragma warning restore
        finally
        {
            this._registration.Dispose();
        }
    }

    /// <summary>
    /// 作業をキャンセル済みとしてマークし、<see cref="Task"/> を <see cref="OperationCanceledException"/> で
    /// 完了させる。ポンプ破棄・キャンセル時に未実行の作業を叩き起こしてワーカーの hang を防ぐ。
    /// </summary>
    public void Cancel(
        CancellationToken cancellationToken)
    {
        this._completion.TrySetCanceled(cancellationToken);
        this._registration.Dispose();
    }
}
