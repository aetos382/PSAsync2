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

    private async PSTask GetItemAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);

        this.WriteItemObject($"item: {path} (ThreadId={Environment.CurrentManagedThreadId})", path, false);
    }
}
