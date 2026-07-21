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

        if (!state.IsCompleted)
        {
            // 未完了の await が一度でもあれば、完了するまでポンプを回す。
            pump.Run(() => state.IsCompleted, cancellationToken);
        }

        // 同期完了・非同期完了のいずれでも、例外があればここで呼び出し元スレッドへ再送出する。
        task.GetAwaiter().GetResult();
    }
}
