using System;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// awaiter に渡す継続を、メインスレッドのポンプへ積む形にラップするヘルパー。
/// </summary>
internal static class PSTaskContinuation
{
#pragma warning disable IDE0370
    private static readonly ContextCallback InvokeContinuation = static state => ((Action)state!).Invoke();
#pragma warning restore IDE0370

    /// <summary>
    /// 継続 (状態機械の MoveNext) を、await 時点の <see cref="ExecutionContext"/> の下で実行し、
    /// <paramref name="pump"/> が存在すればそれをポンプへ Post するデリゲートを返す。
    /// ポンプが無い (RunAsyncMethod の外) 場合は呼び出し元スレッドで実行させる。
    /// </summary>
    /// <remarks>
    /// 継続は常に単一のポンプスレッド上で実行されるため、EC をキャプチャ・復元しなくても
    /// ambient な文脈は持ち越されてしまう。しかしそれでは await をまたいだ AsyncLocal の分離が
    /// 保証されず、メソッド完了後もポンプスレッドへ値が残留しうる。標準の非同期ビルダーと同様、
    /// suspend の時点で EC をキャプチャし継続をその文脈のコピー下で実行することで、正しい流れと
    /// 分離を保証する。"Unsafe" 版の awaiter は EC を流さない契約であり、これを担うのはビルダー側の責務。
    /// </remarks>
    public static Action Wrap(PSTaskPump? pump, Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        // await の suspend 時点 (= ポンプスレッド上で MoveNext を実行中) の文脈を捕捉する。
        var executionContext = ExecutionContext.Capture();

        var runUnderContext =
            executionContext is null
                ? continuation
                : () => ExecutionContext.Run(executionContext, InvokeContinuation, continuation);

        if (pump is null)
        {
            return runUnderContext;
        }

        return () => pump.Post(runUnderContext);
    }
}
