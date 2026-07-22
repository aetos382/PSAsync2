using System;
using System.Management.Automation;
using System.Management.Automation.Provider;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// <see cref="Cmdlet"/> / <see cref="CmdletProvider"/> の停止トークンを取得するための拡張。
/// </summary>
/// <remarks>
/// <para>
/// 拡張プロパティ (C# 14 の <c>extension</c> 構文) ではなく従来型の拡張メソッドにしてあるのは、拡張プロパティが
/// 呼び出し側にも <c>LangVersion 14</c> を要求してしまうため。拡張メソッドはランタイム・言語バージョンの要件を
/// 課さないので、古い <c>LangVersion</c> のモジュール作者でも呼び出せる。
/// </para>
/// </remarks>
public static class CmdletExtensions
{
    /// <summary>
    /// cmdlet 寿命のキャンセルトークンを取得する。あらゆる停止源 (PS 7.6+ のエンジン所有
    /// <c>PipelineStopToken</c>、および <see cref="AsyncMethodRunner.StopAsyncMethods(Cmdlet)"/>) が
    /// 流れ込む統合トークンで、いずれの経路で停止しても落ちる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// cmdlet 寿命の <see cref="AsyncOperationContext"/> が所有するトークンを返す。生の <c>PipelineStopToken</c> は
    /// エンジン停止しか反映せず <see cref="AsyncMethodRunner.StopAsyncMethods(Cmdlet)"/> 経由の停止を
    /// 取りこぼすため、あえて本体プロパティではなく統合トークンを返す。net10.0 では
    /// <see cref="AsyncMethodRunner"/> がエンジンの <c>PipelineStopToken</c> をこのトークンへ吸収するので、
    /// エンジン停止もここに反映される。
    /// </para>
    /// </remarks>
    /// <param name="cmdlet">対象の cmdlet。</param>
    /// <returns>cmdlet 寿命の統合キャンセルトークン。</returns>
    public static CancellationToken GetCancellationToken(
        this Cmdlet cmdlet)
    {
        ArgumentNullException.ThrowIfNull(cmdlet);

        return AsyncOperationContext.GetOrCreate(cmdlet).Token;
    }

    /// <summary>
    /// プロバイダー寿命のキャンセルトークンを取得する。<see cref="AsyncMethodRunner.StopAsyncMethods(CmdletProvider)"/>
    /// 経由の停止が流れ込む統合トークンで、そのトークンが落ちれば進行中・以降の全操作がキャンセルされる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="CmdletProvider"/> には <c>PipelineStopToken</c> が無く、エンジンによる自動吸収の経路も無い。
    /// よってこのトークンを落とすには、Provider が <c>StopProcessing</c> をオーバーライドして
    /// <see cref="AsyncMethodRunner.StopAsyncMethods(CmdletProvider)"/> を呼ぶ配線が必須になる。
    /// </para>
    /// </remarks>
    /// <param name="provider">対象のプロバイダー。</param>
    /// <returns>プロバイダー寿命の統合キャンセルトークン。</returns>
    public static CancellationToken GetCancellationToken(
        this CmdletProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return AsyncOperationContext.GetOrCreate(provider).Token;
    }

    /// <summary>
    /// <see cref="AsyncMethodRunner.RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>
    /// を <c>this.RunAsyncMethod(this.ProcessRecordAsync)</c> の形で呼べるようにする糖衣。
    /// 寿命所有・リンク結合・キャンセル連携は転送先の static メソッドと同一。
    /// </summary>
    /// <param name="cmdlet">実行元の cmdlet。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">タイムアウト等、利用者が任意に渡す外部トークン。cmdlet 寿命トークンと結合される。</param>
    public static void RunAsyncMethod(
        this Cmdlet cmdlet,
        Func<CancellationToken, PSTask> method,
        CancellationToken userToken = default)
    {
        AsyncMethodRunner.RunAsyncMethod(cmdlet, method, userToken);
    }

    /// <summary>
    /// 値を返す版の <see cref="RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>。
    /// <c>ItemExists</c> のような戻り値ありフックを <c>this.RunAsyncMethod(...)</c> の形で回すための糖衣。
    /// </summary>
    /// <typeparam name="T"><paramref name="method"/> が返す値の型。</typeparam>
    /// <param name="cmdlet">実行元の cmdlet。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">タイムアウト等、利用者が任意に渡す外部トークン。cmdlet 寿命トークンと結合される。</param>
    /// <returns><paramref name="method"/> の実行結果。</returns>
    public static T RunAsyncMethod<T>(
        this Cmdlet cmdlet,
        Func<CancellationToken, PSTask<T>> method,
        CancellationToken userToken = default)
    {
        return AsyncMethodRunner.RunAsyncMethod(cmdlet, method, userToken);
    }

    /// <summary>
    /// <see cref="AsyncMethodRunner.StopAsyncMethods(Cmdlet)"/> を <c>this.StopAsyncMethods()</c> の形で
    /// 呼べるようにする糖衣。古い環境の <c>StopProcessing</c> からキャンセルを発火させる連携点。
    /// </summary>
    /// <param name="cmdlet">キャンセル対象の cmdlet。</param>
    public static void StopAsyncMethods(
        this Cmdlet cmdlet)
    {
        AsyncMethodRunner.StopAsyncMethods(cmdlet);
    }

    /// <summary>
    /// <see cref="AsyncMethodRunner.RunAsyncMethod(CmdletProvider, Func{CancellationToken, PSTask}, CancellationToken)"/>
    /// を <c>this.RunAsyncMethod(...)</c> の形で呼べるようにする糖衣。
    /// キャンセル連携の注意は転送先の static メソッドと同じ (Provider では <c>StopProcessing</c> 配線が必須)。
    /// </summary>
    /// <param name="provider">実行元のプロバイダー。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">タイムアウト等、利用者が任意に渡す外部トークン。プロバイダー寿命トークンと結合される。</param>
    public static void RunAsyncMethod(
        this CmdletProvider provider,
        Func<CancellationToken, PSTask> method,
        CancellationToken userToken = default)
    {
        AsyncMethodRunner.RunAsyncMethod(provider, method, userToken);
    }

    /// <summary>
    /// 値を返す版の <see cref="RunAsyncMethod(CmdletProvider, Func{CancellationToken, PSTask}, CancellationToken)"/>。
    /// <c>ItemExists</c> / <c>IsValidPath</c> のような戻り値ありフックを <c>this.RunAsyncMethod(...)</c> の形で回す糖衣。
    /// </summary>
    /// <typeparam name="T"><paramref name="method"/> が返す値の型。</typeparam>
    /// <param name="provider">実行元のプロバイダー。</param>
    /// <param name="method">起動する非同期メソッド。</param>
    /// <param name="userToken">タイムアウト等、利用者が任意に渡す外部トークン。プロバイダー寿命トークンと結合される。</param>
    /// <returns><paramref name="method"/> の実行結果。</returns>
    public static T RunAsyncMethod<T>(
        this CmdletProvider provider,
        Func<CancellationToken, PSTask<T>> method,
        CancellationToken userToken = default)
    {
        return AsyncMethodRunner.RunAsyncMethod(provider, method, userToken);
    }

    /// <summary>
    /// <see cref="AsyncMethodRunner.StopAsyncMethods(CmdletProvider)"/> を <c>this.StopAsyncMethods()</c> の形で
    /// 呼べるようにする糖衣。Provider では <c>StopProcessing</c> のオーバーライドからこれを呼ぶのが停止を反映する唯一の経路。
    /// </summary>
    /// <param name="provider">キャンセル対象のプロバイダー。</param>
    public static void StopAsyncMethods(
        this CmdletProvider provider)
    {
        AsyncMethodRunner.StopAsyncMethods(provider);
    }
}
