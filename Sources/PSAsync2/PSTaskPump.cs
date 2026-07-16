using System;
using System.Collections.Concurrent;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// メインスレッド (ProcessRecord を呼び出したスレッド) 上で継続を実行するためのメッセージポンプ。
/// SynchronizationContext をグローバルに差し替えず、ThreadStatic な現在ポンプを介して
/// awaiter の継続をこのポンプのキューに積み、メインスレッドで順に実行する。
/// </summary>
internal sealed class PSTaskPump :
    IDisposable
{
    [ThreadStatic]
    private static PSTaskPump? _current;

    private readonly BlockingCollection<Action> _queue = new();

    private readonly Thread _pumpThread;

    private PSTaskPump()
    {
        this._pumpThread = Thread.CurrentThread;
    }

    /// <summary>
    /// 現在のスレッドで実行中のポンプ。await の継続はここへ積まれる。
    /// </summary>
    public static PSTaskPump? Current => _current;

    /// <summary>
    /// 新しいポンプを生成し、現在のスレッドを「メインスレッド」として登録する。
    /// </summary>
    public static PSTaskPump Install()
    {
        if (_current is not null)
        {
            throw new InvalidOperationException(
                "別の PSTaskPump が既にこのスレッドで実行中です。ネストした RunAsyncMethod はサポートされません。");
        }

        var pump = new PSTaskPump();
        _current = pump;
        return pump;
    }

    /// <summary>
    /// 継続をポンプのキューに積む。任意のスレッドから安全に呼び出せる。
    /// </summary>
    public void Post(Action continuation)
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
    /// <paramref name="isCompleted"/> が完了を示すまで、メインスレッドでキューを回し続ける。
    /// <paramref name="cancellationToken"/> がシグナルされると <see cref="_queue"/> の待機が中断され、
    /// <see cref="OperationCanceledException"/> が送出される。ただしキャンセル後も、既にキューに
    /// 積まれている継続 (協調的キャンセルで完了へ向かう MoveNext など) は完了まで実行される。
    /// </summary>
    public void Run(Func<bool> isCompleted, CancellationToken cancellationToken)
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

    private void DrainUntilCompleted(Func<bool> isCompleted)
    {
        while (!isCompleted() && this._queue.TryTake(out var continuation))
        {
            continuation();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_current == this)
        {
            _current = null;
        }

        this._queue.Dispose();
    }
}
