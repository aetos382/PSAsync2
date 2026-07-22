using System;
using System.Management.Automation.Provider;
using System.Threading;
using System.Threading.Tasks;

using JetBrains.Annotations;

namespace PSAsync2.SampleModule;

// CmdletProvider から非同期メソッドを回すサンプル。
//
// Cmdlet と同じく RunAsyncMethod(this, ...) で寿命コンテキストを自動所有できる。ただし
// CmdletProvider には PipelineStopToken が無い (停止は Stopping プロパティのポーリングでのみ観測できる)
// ため、Cmdlet の層 1 のような「無設定キャンセル連携」は使えない。よって net10.0 であっても
// StopProcessing をオーバーライドして StopAsyncMethods(this) を呼ぶ配線が必須になる。
//
// 破棄について: Cmdlet はエンジンがパイプライン完了時に IDisposable.Dispose() を自動で呼ぶが、
// CmdletProvider はそうではない (基底クラスが IDisposable を実装しておらず、エンジンはそれを見ない)。
// プロバイダーの破棄フックはプロバイダー削除時にエンジンが呼ぶ Stop() であり、StopProcessing とは別物。
// よって IDisposable は実装せず (実装してもエンジンは呼ばず誤解を招くだけ)、Stop() から明示破棄する。
[CmdletProvider("Test", ProviderCapabilities.None)]
[PublicAPI]
public sealed class TestProvider :
    ItemCmdletProvider
{
    /// <inheritdoc />
    protected override bool IsValidPath(
        string path)
    {
        return !string.IsNullOrEmpty(path);
    }

    /// <inheritdoc />
    protected override void GetItem(
        string path)
    {
        this.RunAsyncMethod(cancellationToken => this.GetItemAsync(path, cancellationToken));
    }

    /// <inheritdoc />
    protected override void StopProcessing()
    {
        // CmdletProvider には PipelineStopToken が無いため、この配線は net10.0 でも省略できない。
        this.StopAsyncMethods();
    }

    /// <inheritdoc />
    protected override void Stop()
    {
        // Stop はプロバイダーがセッションステートから取り除かれる際にエンジンが呼ぶ (StopProcessing の
        // パイプライン停止とは別物)。CmdletProvider には Cmdlet のような自動 Dispose が無いので、寿命
        // コンテキストを即時解放したいなら、この Stop で明示破棄する。破棄は任意で、呼ばなくても
        // 弱参照キーの ConditionalWeakTable と CancellationTokenSource のファイナライザでリークはしない。
        this.DisposeAsyncOperations();
    }

    private async PSTask GetItemAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);

        this.WriteItemObject($"item: {path} (ThreadId={Environment.CurrentManagedThreadId})", path, false);
    }
}
