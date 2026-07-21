using System;
using System.Threading;

#if NET9_0_OR_GREATER
using Lock = System.Threading.Lock;
#else
using Lock = System.Object;
#endif

namespace PSAsync2;

/// <summary>
/// cmdlet インスタンスの寿命に紐づくキャンセルの発生源。
/// <c>BeginProcessing</c> あたりで生成し、<c>StopProcessing</c> から <see cref="Cancel"/> を、
/// <c>Dispose</c> から <see cref="Dispose"/> を呼ぶ。<see cref="Token"/> を各レコードの
/// <see cref="AsyncMethodRunner.RunAsyncMethod(Func{CancellationToken, PSTask}, CancellationToken)"/>
/// に渡すことで、1 度の <see cref="Cancel"/> が進行中のレコードと以降の全レコードに波及する。
/// </summary>
/// <remarks>
/// PowerShell では <c>StopProcessing</c> がワーカースレッドで呼ばれ、その完了を待たずに
/// メインスレッドで <c>Dispose</c> が呼ばれうる。<see cref="CancellationTokenSource"/> の
/// <c>Dispose</c> は他の操作と並行してはならない契約のため、<see cref="Cancel"/> と
/// <see cref="Dispose"/> をロックで直列化し、<see cref="Dispose"/> は進行中の
/// <see cref="Cancel"/> の完了を待ってから破棄する。
/// </remarks>
public sealed class CmdletCancellation :
    IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();

    private bool _disposed;

    /// <summary>
    /// 各レコードの <c>RunAsyncMethod</c> に渡すキャンセルトークン。
    /// <see cref="CancellationTokenSource.Token"/> をそのまま返すため、
    /// クロススレッドでの可視性はトークンソース自身が保証する。
    /// </summary>
    public CancellationToken Token => this._cts.Token;

    /// <summary>
    /// cmdlet の処理全体をキャンセルする。<c>StopProcessing</c> から任意のスレッドで呼び出せる。
    /// 既に <see cref="Dispose"/> 済みの場合は何もしない。
    /// </summary>
    public void Cancel()
    {
        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            this._cts.Cancel();
        }
    }

    /// <summary>
    /// ハンドルを破棄する。進行中の <see cref="Cancel"/> (StopProcessing) があれば、
    /// その完了を待ってから <see cref="CancellationTokenSource"/> を破棄する。
    /// </summary>
    public void Dispose()
    {
        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            this._disposed = true;
            this._cts.Dispose();
        }
    }
}
