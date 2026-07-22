using System;
using System.Management.Automation;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// <c>BeginProcessing</c> / <c>ProcessRecord</c> / <c>EndProcessing</c> の各非同期版を
/// <c>async</c> <see cref="PSTask"/> メソッドとして書けるようにする、オプションの <see cref="Cmdlet"/> 基底クラス。
/// </summary>
/// <remarks>
/// <para>
/// この基底クラスの利用は<b>必須ではない</b>。<see cref="AsyncMethodRunner"/> の静的メソッドを直接呼べば
/// 任意の <see cref="Cmdlet"/> で同じことができる (継承を強いない、という設計目標)。この基底クラスは
/// <c>ProcessRecord</c> → <see cref="AsyncMethodRunner.RunAsyncMethod(Cmdlet, Func{CancellationToken, PSTask}, CancellationToken)"/>
/// の配線と、古い環境での <c>StopProcessing</c> 連携を<b>既定で肩代わりする</b>だけの利便クラスである。
/// </para>
/// <para>
/// 利用者は必要なフェーズの <c>*Async</c> メソッド (<see cref="BeginProcessingAsync"/> /
/// <see cref="ProcessRecordAsync"/> / <see cref="EndProcessingAsync"/>) をオーバーライドするだけでよい。
/// オーバーライドされていないフェーズにはメッセージポンプを立てないため、同期フェーズのオーバーヘッドは無い。
/// </para>
/// <para>
/// キャンセルの寿命は <see cref="AsyncMethodRunner"/> が cmdlet インスタンスに紐づけて所有する。
/// PS 7.6+ (net10.0) では <c>PipelineStopToken</c> が自動で吸収されるため、利用者は何もしなくてよい。
/// 古い環境では、この基底クラスが <c>StopProcessing</c> をオーバーライドして
/// <see cref="AsyncMethodRunner.StopAsyncMethods(Cmdlet)"/> を呼ぶ配線を代行する。
/// </para>
/// </remarks>
public abstract class AsyncCmdlet :
    Cmdlet
{
    /// <summary>
    /// この型が各 <c>*Async</c> メソッドをオーバーライドしているか (= ポンプを立てる必要があるか) の判定結果。
    /// 型ごとに一度だけ算出してキャッシュする。
    /// </summary>
    private readonly AsyncCmdletOverrides _overrides;

    /// <summary>
    /// <see cref="AsyncCmdlet"/> を初期化する。
    /// </summary>
    protected AsyncCmdlet()
    {
        this._overrides = AsyncCmdletOverrides.For(this.GetType());
    }

    /// <inheritdoc />
    protected sealed override void BeginProcessing()
    {
        if (this._overrides.BeginProcessing)
        {
            AsyncMethodRunner.RunAsyncMethod(this, this.BeginProcessingAsync);
        }
    }

    /// <inheritdoc />
    protected sealed override void ProcessRecord()
    {
        if (this._overrides.ProcessRecord)
        {
            AsyncMethodRunner.RunAsyncMethod(this, this.ProcessRecordAsync);
        }
    }

    /// <inheritdoc />
    protected sealed override void EndProcessing()
    {
        if (this._overrides.EndProcessing)
        {
            AsyncMethodRunner.RunAsyncMethod(this, this.EndProcessingAsync);
        }
    }

#if !NET10_0_OR_GREATER
    /// <summary>
    /// パイプラインの停止 (Ctrl+C など) に応じて、進行中および以降の全レコードをキャンセルする。
    /// PS 7.6+ (net10.0) では <c>PipelineStopToken</c> が自動で吸収されるためこの配線は不要で、
    /// 利用者が自由に <c>StopProcessing</c> をオーバーライドできる (この基底クラスは何もしない)。
    /// </summary>
    protected override void StopProcessing()
    {
        AsyncMethodRunner.StopAsyncMethods(this);
    }
#endif

    /// <summary>
    /// <c>BeginProcessing</c> の非同期版。既定では何もしない。
    /// </summary>
    /// <param name="cancellationToken">cmdlet 寿命に紐づくキャンセルトークン。</param>
    protected virtual PSTask BeginProcessingAsync(
        CancellationToken cancellationToken)
    {
        return PSTask.CompletedTask;
    }

    /// <summary>
    /// <c>ProcessRecord</c> の非同期版。既定では何もしない。
    /// </summary>
    /// <param name="cancellationToken">cmdlet 寿命に紐づくキャンセルトークン。</param>
    protected virtual PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        return PSTask.CompletedTask;
    }

    /// <summary>
    /// <c>EndProcessing</c> の非同期版。既定では何もしない。
    /// </summary>
    /// <param name="cancellationToken">cmdlet 寿命に紐づくキャンセルトークン。</param>
    protected virtual PSTask EndProcessingAsync(
        CancellationToken cancellationToken)
    {
        return PSTask.CompletedTask;
    }
}
