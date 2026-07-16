using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.SampleModule;

// このサンプルの要点: Cmdlet に IDisposable は実装していない。
//
// - PS 7.6+ (PipelineStopToken あり / net10.0): StopProcessing のオーバーライドすら不要。
//   エンジン所有のキャンセルトークンを RunAsyncMethod に渡すだけでキャンセル連携が成立する。
// - 古い環境 (net481 / netstandard2.0): PipelineStopToken が無いため StopProcessing を
//   オーバーライドしてキャンセルを発火させる (= 実装者の責務)。ただし CmdletCancellation の
//   Dispose は必須ではない (CancellationTokenSource はファイナライザで後始末される) ため、
//   IDisposable は実装しない。
[Cmdlet(VerbsDiagnostic.Test, "Cmdlet")]
public sealed class TestCmdlet : Cmdlet
{
#if NET10_0_OR_GREATER
    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        AsyncMethodRunner.RunAsyncMethod(this.ProcessRecordAsync, this.PipelineStopToken);
    }
#else
    private readonly CmdletCancellation _cancellation = new();

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        AsyncMethodRunner.RunAsyncMethod(this.ProcessRecordAsync, this._cancellation.Token);
    }

    /// <inheritdoc />
    protected override void StopProcessing()
    {
        this._cancellation.Cancel();
    }
#endif

    private async PSTask ProcessRecordAsync(CancellationToken cancellationToken)
    {
        this.WriteObject($"開始: ThreadId={Environment.CurrentManagedThreadId}");

        await Task.Run(() => { }, cancellationToken);

        this.WriteObject($"Task.Run の後: ThreadId={Environment.CurrentManagedThreadId}");

        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);

        this.WriteObject($"Task.Delay の後: ThreadId={Environment.CurrentManagedThreadId}");

        await this.TestAsync();

        this.WriteObject($"完了: ThreadId={Environment.CurrentManagedThreadId}");
    }

    private async PSTask TestAsync()
    {
        await Task.Yield();

        this.WriteObject($"Task.Yield の後: ThreadId={Environment.CurrentManagedThreadId}");
    }
}
