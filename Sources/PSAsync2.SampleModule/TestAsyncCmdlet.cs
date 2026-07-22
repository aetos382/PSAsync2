using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

using JetBrains.Annotations;

namespace PSAsync2.SampleModule;

// AsyncCmdlet 基底クラスを使ったサンプル。
//
// TestCmdlet (静的 RunAsyncMethod を直接呼ぶ版) と比べると、ProcessRecord の配線も
// 古い環境での StopProcessing オーバーライドも基底クラスが肩代わりするため、
// 利用者は ProcessRecordAsync を書くだけで済む。
//
// この基底クラスの利用は必須ではなく、あくまで既定の配線を代行するだけのもの。
[Cmdlet(VerbsDiagnostic.Test, "AsyncCmdlet")]
[PublicAPI]
public sealed class TestAsyncCmdlet :
    AsyncCmdlet
{
    protected override async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        this.WriteObject($"開始: ThreadId={Environment.CurrentManagedThreadId}");

        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);

        this.WriteObject($"完了: ThreadId={Environment.CurrentManagedThreadId}");
    }
}
