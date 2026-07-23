using System;
using System.Linq;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

using JetBrains.Annotations;

namespace PSAsync2.SampleModule;

// ワーカースレッド直からの出力 API (WriteProgressAsync) のサンプル。
//
// 複数ワーカーを Task.Run で並行に立て、それぞれが独立した ProgressRecord を高頻度に更新する。
// WriteProgress は「処理の途中に高頻度で出す実況」なので、await で一旦メインスレッドへ戻る書き方は
// 馴染まない。そこで WriteProgressAsync が「ワーカー直から積んで、メインスレッドで WriteProgress を
// 実行し終えるのを待つ」形でこれを担う (= PSTaskPump.PostAsync)。
//
// 各ワーカーは activityId 別の進捗バーを同時に伸ばす。これは並行 fan-out + ストリーム出力という
// async cmdlet の花形で、SynchronizationContext を差し替えない PSAsync2 でも安全に動く。
[Cmdlet(VerbsDiagnostic.Test, "ParallelProgress")]
[PublicAPI]
public sealed class TestParallelProgressCmdlet :
    Cmdlet
{
    [Parameter]
    [ValidateRange(1, 100)]
    [PublicAPI]
    public int Workers { get; set; } = 3;

    [Parameter]
    [ValidateRange(1, 100)]
    [PublicAPI]
    public int Steps { get; set; } = 10;

    [Parameter]
    [ValidateRange(0, 10000)]
    [PublicAPI]
    public int DelayMilliseconds { get; set; } = 200;

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        this.RunAsyncMethod(this.ProcessRecordAsync);
    }

#if !NET10_0_OR_GREATER
    /// <inheritdoc />
    protected override void StopProcessing()
    {
        this.StopAsyncMethods();
    }
#endif

    private async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        var workers = Enumerable
            .Range(1, this.Workers)
            .Select(activityId => Task.Run(
                () => this.CountAsync(activityId, cancellationToken),
                cancellationToken));

        await Task.WhenAll(workers);
    }

    private async Task CountAsync(
        int activityId,
        CancellationToken cancellationToken)
    {
        var progress = new ProgressRecord(
            activityId,
            $"Worker {activityId} (ThreadId={Environment.CurrentManagedThreadId})",
            "Counting");

        for (var step = 0; step < this.Steps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Delay(this.DelayMilliseconds, cancellationToken).ConfigureAwait(false);

            progress.PercentComplete = (int)((double)step * 100 / this.Steps);

            // ワーカースレッドの真っ只中から、メインスレッドで WriteProgress を実行してもらう。
            await this.WriteProgressAsync(progress, cancellationToken).ConfigureAwait(false);
        }

        progress.PercentComplete = 100;
        progress.RecordType = ProgressRecordType.Completed;

        await this.WriteProgressAsync(progress, cancellationToken).ConfigureAwait(false);
    }
}
