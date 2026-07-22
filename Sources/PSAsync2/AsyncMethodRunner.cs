using System;
using System.Management.Automation;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// PowerShell の同期メソッド (ProcessRecord など) から非同期メソッドを起動し、
/// その継続を呼び出し元スレッド上で実行するためのエントリポイント。
/// </summary>
public static class AsyncMethodRunner
{
    /// <summary>
    /// <paramref name="method"/> を <paramref name="cmdlet"/> の寿命に紐づけて起動し、完了するまで
    /// 現在のスレッドでメッセージポンプを回す。await の継続は常にこのスレッド (= 呼び出し元スレッド) で実行される。
    /// </summary>
    /// <remarks>
    /// <para>
    /// このオーバーロードは <paramref name="cmdlet"/> を <c>ConditionalWeakTable</c>
    /// のキーとする cmdlet 寿命のコンテキストを自動生成し、その寿命トークンと <paramref name="userToken"/> を
    /// <see cref="CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, CancellationToken)"/> で
    /// 結合したトークンを <paramref name="method"/> に渡す。
    /// </para>
    /// <para>
    /// PS 7.6+ (net10.0) では、エンジン所有の <c>PipelineStopToken</c> をコンテキストの
    /// キャンセル源に自動で吸収させる。よって利用者は <c>StopProcessing</c> のオーバーライドも
    /// <see cref="StopAsyncMethods(Cmdlet)"/> の呼び出しも不要で、停止はコンテキストの寿命トークンに反映される。
    /// 古い環境では <c>StopProcessing</c> から <see cref="StopAsyncMethods(Cmdlet)"/> を呼べば、進行中のレコードと
    /// 以降の全レコードが波及してキャンセルされる。
    /// </para>
    /// <para>
    /// 利用者は寿命トークンを自分で作って持ち回る必要がなく、per-call 寿命のトークンを誤って渡す余地もない。
    /// </para>
    /// </remarks>
    /// <param name="cmdlet">実行元の cmdlet。コンテキストのキーになる。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">
    /// タイムアウト等、利用者が任意に渡す外部トークン。cmdlet 寿命トークンと結合される。
    /// </param>
    public static void RunAsyncMethod(
        Cmdlet cmdlet,
        Func<CancellationToken, PSTask> method,
        CancellationToken userToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);
        ArgumentNullException.ThrowIfNull(method);

        var context = PSTaskContext.GetOrCreate(cmdlet);

#if NET
        // PS 7.6+ ではエンジン所有の PipelineStopToken を cmdlet 寿命のキャンセル源に吸収させる。
        // 一度きりの登録なので、レコードを跨いで何度呼んでも二重登録にはならない。
        context.LinkStopToken(cmdlet.PipelineStopToken);
#endif

        // 寿命トークン (StopProcessing / PipelineStopToken 由来) と利用者トークンを結合する。
        // リンク CTS は寿命トークン側にコールバックを登録するため、レコードごとに Dispose して
        // cmdlet 寿命の CTS へリスナーが積もらないようにする。
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, userToken);

        RunCore(method, linked.Token);
    }

    /// <summary>
    /// <paramref name="method"/> を起動し、完了するまで現在のスレッドでメッセージポンプを回す。
    /// await の継続は常にこのスレッド (= 呼び出し元スレッド) で実行される。
    /// </summary>
    /// <remarks>
    /// 生トークンを直接受け取る低レベルの入口で、キャンセル源の寿命管理を呼び出し側に委ねる。
    /// cmdlet を持たないポンプ機構単体のテスト用であり、公開 API には晒さない。通常の利用では
    /// <see cref="RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>
    /// が cmdlet 寿命のコンテキスト (<see cref="PSTaskContext"/>) を所有する。
    /// </remarks>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="cancellationToken">
    /// メソッドへ渡すと同時に、ポンプの待機を中断するために監視されるトークン。
    /// </param>
    internal static void RunAsyncMethod(
        Func<CancellationToken, PSTask> method,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);

        RunCore(method, cancellationToken);
    }

    /// <summary>
    /// <paramref name="cmdlet"/> に紐づく進行中・以降の全レコードをキャンセルする。
    /// <c>StopProcessing</c> から任意のスレッドで呼び出せる。対応するコンテキストが無ければ何もしない。
    /// </summary>
    /// <remarks>
    /// PS 7.6+ では <c>this.PipelineStopToken</c> を userToken として渡せば
    /// エンジンがキャンセルを管理するため、このメソッドの呼び出しすら不要になる。古い環境で
    /// <c>StopProcessing</c> をオーバーライドできる場合の連携点。
    /// </remarks>
    /// <param name="cmdlet">キャンセル対象の cmdlet。</param>
    public static void StopAsyncMethods(
        Cmdlet cmdlet)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        if (PSTaskContext.TryGet(cmdlet, out var context))
        {
            context.Cancel();
        }
    }

    private static void RunCore(
        Func<CancellationToken, PSTask> method,
        CancellationToken cancellationToken)
    {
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
