#if NET

using System;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.Tests;

/// <summary>
/// PS 7.6+ では、ライブラリが <see cref="Cmdlet.PipelineStopToken"/> をコンテキストへ自動吸収するため、
/// 利用者は StopProcessing のオーバーライドも PipelineStopToken の明示的な受け渡しもせず
/// (= IDisposable も基底クラスも無しで) キャンセル連携できることを検証する。
/// </summary>
[TestClass]
// 実 Runspace を BeginInvoke でワーカースレッド上に回し、Stop() 後のキャンセル継続
// (Task.Delay の OCE → Canceled.Set) がスレッドプールに依存する。他の E2E と並行実行
// されるとプールが飽和し 5 秒 Wait を踏み抜くため、並列バッチから隔離する。
[DoNotParallelize]
public sealed class PipelineStopTokenTests
{
    [TestMethod]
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

        using var shell = PowerShell.Create();
        shell.Runspace = runspace;
        shell.AddCommand("Test-PipelineStop");

        // 別スレッドで非同期に実行し、開始を待ってから Stop する。
        var async = shell.BeginInvoke();

        Assert.IsTrue(
            PipelineStopProbeCommand.Started.Wait(TimeSpan.FromSeconds(5), testCancellationToken),
            "cmdlet が開始しませんでした。");

        // ユーザーの Ctrl+C 相当。PowerShell がワーカースレッドで停止を伝える。
        shell.Stop();

        Assert.IsTrue(
            PipelineStopProbeCommand.StopTokenCanBeCanceledAtStart,
            "ProcessRecord 開始時に PipelineStopToken.CanBeCanceled が false でした。");

        Assert.IsTrue(
            PipelineStopProbeCommand.Canceled.Wait(TimeSpan.FromSeconds(5), testCancellationToken),
            "PipelineStopToken がキャンセルされませんでした。");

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
/// StopProcessing も IDisposable も実装せず、PipelineStopToken を明示的に渡しもしない。
/// ライブラリが RunAsyncMethod(this, ...) の中で PipelineStopToken を自動吸収してキャンセルを受け取る。
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "PipelineStop")]
public sealed class PipelineStopProbeCommand : Cmdlet
{
    public static readonly ManualResetEventSlim Started = new();

    public static readonly ManualResetEventSlim Canceled = new();

#pragma warning disable CA2211 // テスト用
    public static bool StopTokenCanBeCanceledAtStart;
#pragma warning restore CA2211

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        Started.Reset();
        Canceled.Reset();

        StopTokenCanBeCanceledAtStart = this.PipelineStopToken.CanBeCanceled;

        AsyncMethodRunner.RunAsyncMethod(this, this.ProcessRecordAsync);
    }

    private async PSTask ProcessRecordAsync(CancellationToken cancellationToken)
    {
        Started.Set();

        try
        {
            // cancellationToken を尊重して長時間待機。停止されれば OCE で抜ける。
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Canceled.Set();
            throw;
        }
    }
}

#endif
