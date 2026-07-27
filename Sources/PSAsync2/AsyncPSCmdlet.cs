using System;
using System.Management.Automation;
using System.Threading;

namespace PSAsync2;

/// <summary>
/// <c>BeginProcessing</c> / <c>ProcessRecord</c> / <c>EndProcessing</c> の各非同期版を
/// <c>async</c> <see cref="PSTask"/> メソッドとして書けるようにする、オプションの <see cref="PSCmdlet"/> 基底クラス。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AsyncCmdlet"/> と同じ肩代わりを <see cref="PSCmdlet"/> (SessionState / InvokeCommand などに
/// アクセスできる cmdlet) に対して提供する。この基底クラスの利用は<b>必須ではない</b>点も同じで、
/// <see cref="AsyncMethodRunner"/> の静的メソッドを直接呼べば任意の <see cref="PSCmdlet"/> で同じことができる。
/// </para>
/// <para>
/// 詳しい振る舞い (未オーバーライドのフェーズにはポンプを立てない・キャンセル寿命の所有者・
/// 古い環境での <c>StopProcessing</c> 連携・パイプライン完了時の <see cref="IDisposable"/> による
/// コンテキスト破棄) は <see cref="AsyncCmdlet"/> と同一である。
/// </para>
/// </remarks>
public abstract class AsyncPSCmdlet :
    PSCmdlet,
    IDisposable
{
    private readonly AsyncCmdletOverrides _overrides;

    /// <summary>
    /// <see cref="AsyncPSCmdlet"/> を初期化する。
    /// </summary>
    protected AsyncPSCmdlet()
    {
        this._overrides = AsyncCmdletOverrides.For(this.GetType());
    }

    /// <inheritdoc />
    protected sealed override void BeginProcessing()
    {
        if (this._overrides.BeginProcessing)
        {
            this.RunAsyncMethod(this.BeginProcessingAsync);
        }
    }

    /// <inheritdoc />
    protected sealed override void ProcessRecord()
    {
        if (this._overrides.ProcessRecord)
        {
            this.RunAsyncMethod(this.ProcessRecordAsync);
        }
    }

    /// <inheritdoc />
    protected sealed override void EndProcessing()
    {
        if (this._overrides.EndProcessing)
        {
            this.RunAsyncMethod(this.EndProcessingAsync);
        }
    }

#if !NET10_0_OR_GREATER
    /// <summary>
    /// パイプラインの停止 (Ctrl+C など) に応じて、進行中および以降の全レコードをキャンセルする。
    /// PS 7.6+ (net10.0) では <c>PipelineStopToken</c> が自動で吸収されるためこのオーバーライドは不要で、
    /// 利用者が自由に <c>StopProcessing</c> をオーバーライドできる (この基底クラスは何もしない)。
    /// </summary>
    protected override void StopProcessing()
    {
        this.StopAsyncMethods();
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

    /// <summary>
    /// パイプライン完了時にエンジンが呼ぶ。非同期実行コンテキストを破棄したうえで、
    /// 派生クラスの <see cref="Dispose(bool)"/> によるクリーンアップを行う。
    /// </summary>
    public void Dispose()
    {
        this.Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// リソースを解放する。<paramref name="disposing"/> が <c>true</c> のとき、この基底クラスは
    /// 非同期実行コンテキスト (キャンセル源) を明示破棄する。独自のリソースを持つ派生クラスは、
    /// これをオーバーライドして <c>base.Dispose(disposing)</c> を呼びつつ自前の解放を足す。
    /// </summary>
    /// <param name="disposing">
    /// マネージリソースを解放してよいなら <c>true</c> (<see cref="Dispose()"/> からの呼び出し)。
    /// </param>
    protected virtual void Dispose(
        bool disposing)
    {
        if (disposing)
        {
            this.DisposeAsyncOperations();
        }
    }
}
