using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using JetBrains.Annotations;

#if NET9_0_OR_GREATER
using Lock = System.Threading.Lock;
#else
using Lock = System.Object;
#endif

namespace PSAsync2;

/// <summary>
/// メインスレッド (ProcessRecord を呼び出したスレッド) 上で継続を実行するためのメッセージポンプ。
/// SynchronizationContext をグローバルに差し替えず、ThreadStatic な現在ポンプを介して
/// awaiter の継続をこのポンプのキューに積み、メインスレッドで順に実行する。
/// </summary>
internal sealed class PSTaskPump :
    IDisposable
{
    private readonly BlockingCollection<Action> _queue = [];

    private readonly Thread _pumpThread;

    /// <summary>
    /// 投入済みだがまだ実行 (または破棄) されていない <see cref="PumpWorkItem"/> の集合。
    /// 破棄時にここへ残った作業を叩き起こしてワーカーの hang を防ぐ。<see cref="_gate"/> で保護する。
    /// </summary>
    private readonly HashSet<PumpWorkItem> _pending = [];

    private readonly Lock _gate = new();

    private bool _disposed;

    private PSTaskPump()
    {
        this._pumpThread = Thread.CurrentThread;
    }

    /// <summary>
    /// 現在のスレッドで実行中のポンプ。await の継続はここへ積まれる。
    /// </summary>
    [field: ThreadStatic]
    public static PSTaskPump? Current { get; private set; }

    /// <summary>
    /// 新しいポンプを生成し、現在のスレッドを「メインスレッド」として登録する。
    /// </summary>
    [MustDisposeResource]
    public static PSTaskPump Install()
    {
        if (Current is not null)
        {
            throw new InvalidOperationException(
                "別の PSTaskPump が既にこのスレッドで実行中です。ネストした RunAsyncMethod はサポートされません。");
        }

        var pump = new PSTaskPump();
        Current = pump;
        return pump;
    }

    /// <summary>
    /// 継続をポンプのキューに積む。任意のスレッドから安全に呼び出せる。
    /// </summary>
    public void Post(
        Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        try
        {
            this._queue.Add(continuation);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // キャンセル後にポンプが破棄された後、放置されたバックグラウンド処理から
            // 遅れて継続が届くことがある。実行するスレッドはもう居ないため無視する。
        }
    }

    /// <summary>
    /// <paramref name="action"/> をポンプのキューに積み、それがメインスレッドで実行し終わるのを待てる
    /// <see cref="Task"/> を返す。ワーカースレッドの真っ只中から <c>await pump.PostAsync(...)</c> の形で
    /// メインスレッドへ処理を渡すために使う (<c>WriteProgress</c> などの元スレッド保証が要る出力 API)。
    /// 任意のスレッドから安全に呼び出せる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 投げっぱなしの <see cref="Post(Action)"/> と違い、完了を待っている人がいる。ポンプが破棄・
    /// キャンセルされた場合、キューに残った (または以後届いた) 作業は <see cref="OperationCanceledException"/>
    /// で叩き起こされ、ワーカーが永遠に待ち続けて hang するのを防ぐ。
    /// </para>
    /// </remarks>
    /// <param name="action">メインスレッドで実行する作業。</param>
    /// <param name="cancellationToken">この作業をキャンセルするトークン。</param>
    /// <returns>作業の完了を表すタスク。</returns>
    public Task PostAsync(
        Action action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        return this.PostAsync<VoidResult>(
            () =>
            {
                action();
                return default;
            },
            cancellationToken);
    }

    /// <summary>
    /// <paramref name="function"/> をポンプのキューに積み、それがメインスレッドで実行し終わって
    /// <typeparamref name="T"/> の結果を返すのを待てる <see cref="Task{TResult}"/> を返す。
    /// <see cref="PostAsync(Action, CancellationToken)"/> の戻り値あり版で、<c>ShouldProcess</c> のように
    /// メインスレッドで判定した結果をワーカーへ返す出力 API のために使う。任意のスレッドから安全に呼び出せる。
    /// </summary>
    /// <typeparam name="T">作業が返す結果の型。</typeparam>
    /// <param name="function">メインスレッドで実行し、その戻り値を待機側へ返す作業。</param>
    /// <param name="cancellationToken">この作業をキャンセルするトークン。</param>
    /// <returns>作業の結果を表すタスク。</returns>
    public Task<T> PostAsync<T>(
        Func<T> function,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(function);

        var item = new PumpWorkItem<T>(function, cancellationToken);

        lock (this._gate)
        {
            if (this._disposed)
            {
                // 破棄後に届いた作業はメインスレッドで実行されないため、待機側を即座に叩き起こす。
                item.Cancel(cancellationToken);
                return item.Task;
            }

            this._pending.Add(item);
        }

        this.Post(() =>
        {
            lock (this._gate)
            {
                // 破棄が先着して既に叩き起こし済みなら、二重実行しない。
                if (!this._pending.Remove(item))
                {
                    return;
                }
            }

            item.Invoke();
        });

        return item.Task;
    }

    /// <summary>
    /// <paramref name="isCompleted"/> が完了を示すまで、メインスレッドでキューを回し続ける。
    /// <paramref name="cancellationToken"/> がシグナルされると <see cref="_queue"/> の待機が中断され、
    /// <see cref="OperationCanceledException"/> が送出される。ただしキャンセル後も、既にキューに
    /// 積まれている継続 (協調的キャンセルで完了へ向かう MoveNext など) は完了まで実行される。
    /// </summary>
    internal void Run(
        [InstantHandle] Func<bool> isCompleted,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isCompleted);

        if (Thread.CurrentThread != this._pumpThread)
        {
            throw new InvalidOperationException(
                "PSTaskPump.Run はポンプを生成したスレッドから呼び出す必要があります。");
        }

        while (!isCompleted())
        {
            Action continuation;

            try
            {
                continuation = this._queue.Take(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // キャンセル後は、残っている継続を待機なしで捌けるだけ捌いて完了を目指す。
                // ユーザーコードが CancellationToken を尊重していれば、これで完了に至る。
                this.DrainUntilCompleted(isCompleted);
                throw;
            }

            continuation();
        }
    }

    private void DrainUntilCompleted(
        [InstantHandle] Func<bool> isCompleted)
    {
        while (!isCompleted() && this._queue.TryTake(out var continuation))
        {
            continuation();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Current == this)
        {
            Current = null;
        }

        // 未実行の PostAsync 作業を叩き起こし、await 中のワーカーが永遠に待ち続けるのを防ぐ。
        PumpWorkItem[] pending;

        lock (this._gate)
        {
            this._disposed = true;
            pending = this._pending.ToArray();
            this._pending.Clear();
        }

        foreach (var item in pending)
        {
            item.Cancel(new CancellationToken(canceled: true));
        }

        this._queue.Dispose();
    }
}
