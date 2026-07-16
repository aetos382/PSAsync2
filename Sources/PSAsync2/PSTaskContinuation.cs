using System;

namespace PSAsync2;

/// <summary>
/// awaiter に渡す継続を、メインスレッドのポンプへ積む形にラップするヘルパー。
/// </summary>
internal static class PSTaskContinuation
{
    /// <summary>
    /// <paramref name="pump"/> が存在すれば継続をポンプへ Post するデリゲートを返す。
    /// ポンプが無い (RunAsyncMethod の外) 場合は継続をそのまま返し、呼び出し元スレッドで実行させる。
    /// </summary>
    public static Action Wrap(PSTaskPump? pump, Action continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        if (pump is null)
        {
            return continuation;
        }

        return () => pump.Post(continuation);
    }
}
