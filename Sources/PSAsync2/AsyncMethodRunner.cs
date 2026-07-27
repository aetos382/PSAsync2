using System;
using System.Management.Automation;
using System.Management.Automation.Provider;
using System.Threading;

using JetBrains.Annotations;

namespace PSAsync2;

/// <summary>
/// PowerShell の同期メソッド (ProcessRecord など) から非同期メソッドを起動し、
/// その継続を呼び出し元スレッド上で実行するためのエントリポイント。
/// </summary>
/// <remarks>
/// この型は<b>内部実装</b>であり、利用者向けの公開入口は <see cref="CmdletExtensions"/> の拡張メソッド
/// (<c>this.RunAsyncMethod(...)</c> / <c>this.StopAsyncMethods()</c>) と、オプションの基底クラス
/// <see cref="AsyncCmdlet"/> / <see cref="AsyncPSCmdlet"/>、および <c>[AsyncCmdlet]</c> を入口にした
/// Source Generator が生成するコードである。それらはいずれも最終的にこの型へ委譲する。
/// </remarks>
internal static class AsyncMethodRunner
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
        [InstantHandle] Func<CancellationToken, PSTask> method,
        CancellationToken userToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);
        ArgumentNullException.ThrowIfNull(method);

        RunWithOwnerLifetime(cmdlet, method, userToken);
    }

    /// <summary>
    /// <paramref name="method"/> を <paramref name="provider"/> の寿命に紐づけて起動し、完了するまで
    /// 現在のスレッドでメッセージポンプを回す。<see cref="RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>
    /// の <see cref="CmdletProvider"/> 版。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="CmdletProvider"/> には <c>PipelineStopToken</c> が無い (停止は <c>Stopping</c> プロパティの
    /// ポーリングでのみ観測できる)。よって cmdlet の層 1 のような「無設定キャンセル連携」は使えず、
    /// Provider では <c>StopProcessing</c> をオーバーライドして <see cref="StopAsyncMethods(CmdletProvider)"/> を
    /// 呼ぶことが<b>必須</b>になる (net10.0 でも同じ)。それ以外の寿命トークン所有・リンク結合の仕組みは
    /// cmdlet 版と同一である。
    /// </para>
    /// </remarks>
    /// <param name="provider">実行元のプロバイダー。コンテキストのキーになる。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">
    /// タイムアウト等、利用者が任意に渡す外部トークン。プロバイダー寿命トークンと結合される。
    /// </param>
    public static void RunAsyncMethod(
        CmdletProvider provider,
        [InstantHandle] Func<CancellationToken, PSTask> method,
        CancellationToken userToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(method);

        RunWithOwnerLifetime(provider, method, userToken);
    }

    /// <summary>
    /// 値を返す <paramref name="method"/> を <paramref name="cmdlet"/> の寿命に紐づけて起動し、完了するまで
    /// 現在のスレッドでメッセージポンプを回して結果を返す。<c>bool</c> を返す <c>ItemExists</c> のような
    /// 戻り値ありフックを非同期化するための版。寿命所有・リンク結合・キャンセル連携は
    /// <see cref="RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/> と同一。
    /// </summary>
    /// <typeparam name="T"><paramref name="method"/> が返す値の型。</typeparam>
    /// <param name="cmdlet">実行元の cmdlet。コンテキストのキーになる。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">
    /// タイムアウト等、利用者が任意に渡す外部トークン。cmdlet 寿命トークンと結合される。
    /// </param>
    /// <returns><paramref name="method"/> の実行結果。</returns>
    public static T RunAsyncMethod<T>(
        Cmdlet cmdlet,
        [InstantHandle] Func<CancellationToken, PSTask<T>> method,
        CancellationToken userToken = default)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);
        ArgumentNullException.ThrowIfNull(method);

        return RunWithOwnerLifetime(cmdlet, method, userToken);
    }

    /// <summary>
    /// 値を返す <paramref name="method"/> を <paramref name="provider"/> の寿命に紐づけて起動し、完了するまで
    /// 現在のスレッドでメッセージポンプを回して結果を返す。
    /// <see cref="RunAsyncMethod{T}(Cmdlet, Func{CancellationToken, PSTask{T}}, CancellationToken)"/> の
    /// <see cref="CmdletProvider"/> 版で、戻り値ありフック (<c>ItemExists</c> / <c>IsValidPath</c> など) の
    /// 非同期化に使う。キャンセル連携の注意は
    /// <see cref="RunAsyncMethod(CmdletProvider, Func{CancellationToken, PSTask}, CancellationToken)"/> と同じ。
    /// </summary>
    /// <typeparam name="T"><paramref name="method"/> が返す値の型。</typeparam>
    /// <param name="provider">実行元のプロバイダー。コンテキストのキーになる。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">
    /// タイムアウト等、利用者が任意に渡す外部トークン。プロバイダー寿命トークンと結合される。
    /// </param>
    /// <returns><paramref name="method"/> の実行結果。</returns>
    public static T RunAsyncMethod<T>(
        CmdletProvider provider,
        [InstantHandle] Func<CancellationToken, PSTask<T>> method,
        CancellationToken userToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(method);

        return RunWithOwnerLifetime(provider, method, userToken);
    }

    /// <summary>
    /// 実行主体 (<paramref name="owner"/>) 寿命のコンテキストを取得し、その寿命トークンと
    /// <paramref name="userToken"/> を結合したトークンで <paramref name="method"/> を回す共通実装。
    /// </summary>
    private static void RunWithOwnerLifetime(
        object owner,
        [InstantHandle] Func<CancellationToken, PSTask> method,
        CancellationToken userToken)
    {
        // PS 7.6+ の Cmdlet ではエンジン所有の PipelineStopToken を、コンテキスト生成時 (GetOrCreate) に
        // 寿命のキャンセル源へ吸収済み。よってここでは寿命トークン (context.Token) を辿るだけでよい。
        var context = AsyncOperationContext.GetOrCreate(owner);

        // 寿命トークン (StopProcessing / PipelineStopToken 由来) と利用者トークンを結合する。
        // リンク CTS は寿命トークン側にコールバックを登録するため、レコードごとに Dispose して
        // 寿命の CTS へリスナーが積もらないようにする。
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, userToken);

        RunCore(method, linked.Token, context);
    }

    /// <summary>
    /// <see cref="RunWithOwnerLifetime(object, Func{CancellationToken, PSTask}, CancellationToken)"/> の
    /// 値を返す版。
    /// </summary>
    [MustUseReturnValue]
    private static T RunWithOwnerLifetime<T>(
        object owner,
        [InstantHandle] Func<CancellationToken, PSTask<T>> method,
        CancellationToken userToken)
    {
        var context = AsyncOperationContext.GetOrCreate(owner);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, userToken);

        return RunCore(method, linked.Token, context);
    }

    /// <summary>
    /// <paramref name="method"/> を起動し、完了するまで現在のスレッドでメッセージポンプを回す。
    /// await の継続は常にこのスレッド (= 呼び出し元スレッド) で実行される。
    /// </summary>
    /// <remarks>
    /// 生トークンを直接受け取る低レベルの入口で、キャンセル源の寿命管理を呼び出し側に委ねる。
    /// cmdlet を持たないポンプ機構単体のテスト用であり、公開 API には晒さない。通常の利用では
    /// <see cref="RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>
    /// が cmdlet 寿命のコンテキスト (<see cref="AsyncOperationContext"/>) を所有する。
    /// </remarks>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="cancellationToken">
    /// メソッドへ渡すと同時に、ポンプの待機を中断するために監視されるトークン。
    /// </param>
    internal static void RunAsyncMethod(
        [InstantHandle] Func<CancellationToken, PSTask> method,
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

        StopOwner(cmdlet);
    }

    /// <summary>
    /// <paramref name="provider"/> に紐づく進行中・以降の全操作をキャンセルする。
    /// <c>StopProcessing</c> から任意のスレッドで呼び出せる。対応するコンテキストが無ければ何もしない。
    /// </summary>
    /// <remarks>
    /// <see cref="CmdletProvider"/> には <c>PipelineStopToken</c> が無いため、Provider では
    /// <c>StopProcessing</c> のオーバーライドからこのメソッドを呼ぶのが停止を反映する唯一の経路になる。
    /// </remarks>
    /// <param name="provider">キャンセル対象のプロバイダー。</param>
    public static void StopAsyncMethods(
        CmdletProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        StopOwner(provider);
    }

    private static void StopOwner(
        object owner)
    {
        if (AsyncOperationContext.TryGet(owner, out var context))
        {
            context.Cancel();
        }
    }

    private static void RunCore(
        [InstantHandle] Func<CancellationToken, PSTask> method,
        CancellationToken cancellationToken,
        AsyncOperationContext? context = null)
    {
        using var pump = PSTaskPump.Install();

        // ワーカースレッドの出力 API (WriteProgressAsync 等) がこのポンプを引けるよう、
        // フェーズの間だけコンテキストにポンプを結び付ける。context が無い (単体テスト用の
        // 生トークン経路) 場合はワーカー直出力の対象外なので結び付けない。
        context?.AttachPump(pump);

        try
        {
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
        finally
        {
            context?.DetachPump(pump);
        }
    }

    private static T RunCore<T>(
        [InstantHandle] Func<CancellationToken, PSTask<T>> method,
        CancellationToken cancellationToken,
        AsyncOperationContext? context = null)
    {
        using var pump = PSTaskPump.Install();

        context?.AttachPump(pump);

        try
        {
            var task = method(cancellationToken);
            var state = task.State;

            if (!state.IsCompleted)
            {
                // 未完了の await が一度でもあれば、完了するまでポンプを回す。
                pump.Run(() => state.IsCompleted, cancellationToken);
            }

            // 同期完了・非同期完了のいずれでも、例外があればここで呼び出し元スレッドへ再送出する。
            // 完了していれば結果を、例外があれば再送出して返す。
            return task.GetAwaiter().GetResult();
        }
        finally
        {
            context?.DetachPump(pump);
        }
    }
}
