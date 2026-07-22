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
}
