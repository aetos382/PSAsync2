using System;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

/// <summary>
/// PS 7.6+ では、ライブラリが <see cref="Cmdlet.PipelineStopToken"/> をコンテキストへ自動吸収するため、
/// 利用者は StopProcessing のオーバーライドも PipelineStopToken の明示的な受け渡しもせず
/// (= IDisposable も基底クラスも無しで) キャンセル連携できることを検証する。
/// </summary>
[TestClass]
public sealed class PipelineStopTokenTests
{
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void PipelineStopTokenでStopProcessingなしにキャンセルできる()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var iss = InitialSessionState.CreateDefault2();

        iss.Commands.Add(new SessionStateCmdletEntry(
            "Test-PipelineStop",
            typeof(PipelineStopProbeCommand),
            helpFileName: null));

        using var runspace = RunspaceFactory.CreateRunspace(iss);
        runspace.Open();

        var signal = new PipelineStopProbeSignal();

        using var shell = PowerShell.Create();
        shell.Runspace = runspace;
        shell.AddCommand("Test-PipelineStop").AddParameter("Signal", signal);

        // 別スレッドで非同期に実行し、開始を待ってから Stop する。
        var async = shell.BeginInvoke();

        // タイムアウトした場合は Timeout 属性の CooperativeCancellation により
        // OperationCanceledException が送出され、そのままテスト失敗として報告される。
        signal.Started.Task.Wait(testCancellationToken);

        // ユーザーの Ctrl+C 相当。PowerShell がワーカースレッドで停止を伝える。
        shell.Stop();

        Assert.IsTrue(
            signal.StopTokenCanBeCanceledAtStart,
            "ProcessRecord 開始時に PipelineStopToken.CanBeCanceled が false でした。");

        signal.Canceled.Task.Wait(testCancellationToken);

        try
        {
            shell.EndInvoke(async);
        }
        catch (PipelineStoppedException)
        {
            // 停止時の想定内の例外。
        }
    }

    public PipelineStopTokenTests(
        TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);

        this._testContext = testContext;
    }

    private readonly TestContext _testContext;
}

/// <summary>
/// <see cref="PipelineStopProbeCommand"/> の実行状況を、in-process 実行のテストへ通知するためのシグナル。
/// テストごとに新しいインスタンスを渡すことで、テスト間の状態共有を避ける。
/// </summary>
public sealed class PipelineStopProbeSignal
{
    public TaskCompletionSource<bool> Started { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource<bool> Canceled { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool StopTokenCanBeCanceledAtStart { get; set; }
}

/// <summary>
/// StopProcessing も IDisposable も実装せず、PipelineStopToken を明示的に渡しもしない。
/// ライブラリが RunAsyncMethod(this, ...) の中で PipelineStopToken を自動吸収してキャンセルを受け取る。
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "PipelineStop")]
public sealed class PipelineStopProbeCommand : Cmdlet
{
    [Parameter(Mandatory = true)]
    public required PipelineStopProbeSignal Signal { get; set; }

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        this.Signal.StopTokenCanBeCanceledAtStart = this.PipelineStopToken.CanBeCanceled;

        try
        {
            AsyncMethodRunner.RunAsyncMethod(this, this.ProcessRecordAsync);
        }
        catch (OperationCanceledException)
        {
            // ポンプ自身の Take() が先に中断される経路と、Task.Delay 側の継続が中断される経路の
            // どちらが勝っても検知できるよう、ここで一元的にシグナルする。
            this.Signal.Canceled.TrySetResult(true);
            throw;
        }
    }

    private async PSTask ProcessRecordAsync(CancellationToken cancellationToken)
    {
        this.Signal.Started.TrySetResult(true);

        // cancellationToken を尊重して待機し、停止されれば OCE で抜ける。
        // キャンセルされない限り自然完了しないことが本質なので無限待機にする。
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}
