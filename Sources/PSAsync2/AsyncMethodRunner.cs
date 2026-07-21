using System;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// PowerShell の同期メソッド (ProcessRecord など) から非同期メソッドを起動し、
/// その継続を呼び出し元スレッド上で実行するためのエントリポイント。
/// </summary>
public static class AsyncMethodRunner
{
    /// <summary>
    /// <paramref name="method"/> を起動し、完了するまで現在のスレッドでメッセージポンプを回す。
    /// await の継続は常にこのスレッド (= 呼び出し元スレッド) で実行される。
    /// </summary>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="cancellationToken">
    /// メソッドへ渡すと同時に、ポンプの待機を中断するために監視されるトークン。
    /// </param>
    public static void RunAsyncMethod(
        Func<CancellationToken, PSTask> method,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);

        using var pump = PSTaskPump.Install();

        var task = method(cancellationToken);
        var state = task.State;

        if (state.IsCompleted)
        {
            // 一度も await せずに完了した (同期的に終わった) 場合。
            return;
        }

        pump.Run(() => state.IsCompleted, cancellationToken);

        // 例外があればここで呼び出し元スレッドに再送出する。
        task.GetAwaiter().GetResult();
    }
}
