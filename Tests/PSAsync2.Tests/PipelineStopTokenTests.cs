#if NET

using System;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.Tests;

/// <summary>
/// PS 7.6+ の <see cref="Cmdlet.PipelineStopToken"/> を使えば、StopProcessing を
/// オーバーライドせず (= IDisposable も基底クラスも無しで) キャンセル連携できることを検証する。
/// </summary>
[TestClass]
public sealed class PipelineStopTokenTests
{
    [TestMethod]
    public void PipelineStopTokenでStopProcessingなしにキャンセルできる()
    {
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
            PipelineStopProbeCommand.Started.Wait(TimeSpan.FromSeconds(5)),
            "cmdlet が開始しませんでした。");

        // ユーザーの Ctrl+C 相当。PowerShell がワーカースレッドで停止を伝える。
        shell.Stop();

        Assert.IsTrue(
            PipelineStopProbeCommand.Canceled.Wait(TimeSpan.FromSeconds(5)),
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
}

/// <summary>
/// StopProcessing も IDisposable も実装しない。PipelineStopToken だけでキャンセルを受け取る。
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "PipelineStop")]
public sealed class PipelineStopProbeCommand : Cmdlet
{
    public static readonly ManualResetEventSlim Started = new();

    public static readonly ManualResetEventSlim Canceled = new();

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        Started.Reset();
        Canceled.Reset();

        AsyncMethodRunner.RunAsyncMethod(this.ProcessRecordAsync, this.PipelineStopToken);
    }

    private async PSTask ProcessRecordAsync(CancellationToken cancellationToken)
    {
        Started.Set();

        try
        {
            // ct を尊重して長時間待機。停止されれば OCE で抜ける。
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
