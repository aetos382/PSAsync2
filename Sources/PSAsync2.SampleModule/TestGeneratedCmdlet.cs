using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

using JetBrains.Annotations;

namespace PSAsync2.SampleModule;

// [AsyncCmdlet] マーカー属性 + Source Generator を使ったサンプル。
//
// 基底クラス (AsyncCmdlet) も静的直呼び (TestCmdlet) も使わず、素の Cmdlet を partial にして
// [AsyncCmdlet] を付けるだけ。利用者は ProcessRecordAsync を書くだけで、Source Generator が
//   protected override void ProcessRecord() => this.RunAsyncMethod(this.ProcessRecordAsync);
// と、古い環境向けの
//   protected override void StopProcessing() => this.StopAsyncMethods();
// を別ファイル (TestGeneratedCmdlet.g.cs 相当) に生成する。
//
// フェーズごとに独立して生成されるため、非同期にしたいフェーズの *Async だけ書けばよい。
// 同期処理のみ必要なフェーズは、自分で同期メソッドをオーバーライドすれば Generator はそのフェーズを
// 生成しない (カスタム同期実装が尊重される)。
[Cmdlet(VerbsDiagnostic.Test, "GeneratedCmdlet")]
[AsyncCmdlet]
[PublicAPI]
public sealed partial class TestGeneratedCmdlet :
    Cmdlet
{
    private async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        this.WriteObject($"開始: ThreadId={Environment.CurrentManagedThreadId}");

        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);

        this.WriteObject($"完了: ThreadId={Environment.CurrentManagedThreadId}");
    }
}
