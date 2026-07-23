using System;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2;

/// <summary>
/// <see cref="PSTaskPump.PostAsync(Action, CancellationToken)"/> などでキューに積まれる作業単位の
/// 非ジェネリック基底。ポンプは結果型 <c>T</c> に依存せず作業を追跡し、
/// 破棄時に <see cref="Cancel"/> で叩き起こすため、型引数を持たないこの基底を通じて扱う。
/// </summary>
/// <remarks>
/// <para>
/// 投げっぱなしの継続 (<see cref="PSTaskPump.Post(Action)"/>) と違い、こちらは「完了を待っている人」が
/// いる。よってポンプ破棄・キャンセル時に未実行のまま握り潰すとワーカーが永遠に待ち続けて hang する。
/// <see cref="Cancel"/> で残務を <see cref="OperationCanceledException"/> により叩き起こすのはこのためである。
/// </para>
/// </remarks>
internal abstract class PumpWorkItem
{
    /// <summary>
    /// メインスレッド (ポンプスレッド) で作業を実行し、その結果を待機側のタスクに反映する。
    /// </summary>
    public abstract void Invoke();

    /// <summary>
    /// 作業をキャンセル済みとしてマークし、待機側のタスクを <see cref="OperationCanceledException"/> で
    /// 完了させる。ポンプ破棄・キャンセル時に未実行の作業を叩き起こしてワーカーの hang を防ぐ。
    /// </summary>
    public abstract void Cancel(
        CancellationToken cancellationToken);
}

/// <summary>
/// メインスレッド (ポンプスレッド) で <typeparamref name="T"/> を返す作業を実行し、その完了・例外・
/// キャンセルを <see cref="Task"/> を通じて投入元のワーカースレッドへ伝える <see cref="PumpWorkItem"/>。
/// </summary>
/// <remarks>
/// <para>
/// 完了通知はワーカースレッドからの <c>await</c> をまたぐクロススレッド境界を持つため、
/// <see cref="PSTaskState{T}"/> ではなくスレッドセーフな <see cref="TaskCompletionSource{TResult}"/> を使う。
/// 値を返さない作業 (<c>WriteObject</c> など) は結果型に <see cref="VoidResult"/> を据える。
/// </para>
/// </remarks>
/// <typeparam name="T">作業が返す結果の型。</typeparam>
internal sealed class PumpWorkItem<T> :
    PumpWorkItem
{
    private readonly Func<T> _function;

    private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly CancellationTokenRegistration _registration;

    /// <param name="function">メインスレッドで実行し、その戻り値を <see cref="Task"/> に反映する作業。</param>
    /// <param name="cancellationToken">
    /// この作業をキャンセルするトークン。シグナルされると、実行前でも待機中のワーカーを叩き起こす。
    /// </param>
    public PumpWorkItem(
        Func<T> function,
        CancellationToken cancellationToken)
    {
        this._function = function;

        if (cancellationToken.CanBeCanceled)
        {
#if NET

            this._registration = cancellationToken.UnsafeRegister(
                static (state, token) => ((PumpWorkItem<T>)state!)._completion.TrySetCanceled(token),
                this);

#else

            this._registration = cancellationToken.Register(
                state => ((PumpWorkItem<T>)state)._completion.TrySetCanceled(cancellationToken),
                this);
#endif
        }
    }

    /// <summary>
    /// 作業の完了を表すタスク。投入元のワーカースレッドがこれを <c>await</c> する。
    /// </summary>
    public Task<T> Task => this._completion.Task;

    /// <inheritdoc />
    public override void Invoke()
    {
        // 実行前に既にキャンセル (ポンプ破棄・トークン発火) 済みなら、作業は行わない。
        if (this._completion.Task.IsCompleted)
        {
            return;
        }

        try
        {
            var result = this._function();
            this._completion.TrySetResult(result);
        }
        catch (OperationCanceledException ex)
        {
            this._completion.TrySetCanceled(ex.CancellationToken);
        }
#pragma warning disable CA1031
        catch (Exception ex)
        {
            // ユーザーの作業が投げた任意の例外を await 元へ橋渡しするのが役割。
            this._completion.TrySetException(ex);
        }
#pragma warning restore
        finally
        {
            this._registration.Dispose();
        }
    }

    /// <inheritdoc />
    public override void Cancel(
        CancellationToken cancellationToken)
    {
        this._completion.TrySetCanceled(cancellationToken);
        this._registration.Dispose();
    }
}
