using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Threading;
using System.Threading.Tasks;

using JetBrains.Annotations;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

/// <summary>
/// オプション基底クラス <see cref="AsyncCmdlet"/> の E2E テスト。
/// 静的 <see cref="AsyncMethodRunner"/> を直接呼ぶ場合と同じく、継続がパイプラインスレッドに戻ること、
/// および未オーバーライドのフェーズにはポンプが立たない (副作用が出ない) ことを検証する。
/// </summary>
[TestClass]
public sealed class AsyncCmdletTests
{
    [TestMethod]
    public void AsyncCmdlet_全await後の継続がパイプラインスレッドで実行される()
    {
        var results = InvokeCommand<AsyncCmdletProbeCommand>(
            AsyncCmdletProbeCommand.Verb,
            AsyncCmdletProbeCommand.Noun);

        var threadIds = results
            .Select(o => o.BaseObject)
            .OfType<int>()
            .ToList();

        Assert.IsGreaterThanOrEqualTo(4, threadIds.Count, $"出力が不足しています: {threadIds.Count} 件。");

        var first = threadIds[0];
        foreach (var id in threadIds)
        {
            Assert.AreEqual(first, id, "await の後の継続が別スレッドで実行されました。");
        }
    }

    [TestMethod]
    public void AsyncCmdlet_オーバーライドしていないフェーズは呼ばれない()
    {
        // ProcessRecordAsync だけをオーバーライドした cmdlet。Begin/End は既定実装のまま。
        var results = InvokeCommand<ProcessOnlyCommand>(
            ProcessOnlyCommand.Verb,
            ProcessOnlyCommand.Noun);

        var phases = results
            .Select(o => o.BaseObject)
            .OfType<string>()
            .ToList();

        // ProcessRecordAsync の 1 件だけが出力され、Begin/End は動いていないこと。
        Assert.AreSequenceEqual(["process"], phases);
    }

    [TestMethod]
    public void AsyncCmdlet_全フェーズをオーバーライドすると順に実行される()
    {
        var results = InvokeCommand<AllPhasesCommand>(
            AllPhasesCommand.Verb,
            AllPhasesCommand.Noun);

        var phases = results
            .Select(o => o.BaseObject)
            .OfType<string>()
            .ToList();

        Assert.AreSequenceEqual(["begin", "process", "end"], phases);
    }

    [TestMethod]
    public void AsyncCmdlet_Disposeで寿命コンテキストが破棄される()
    {
        var cmdlet = new AllPhasesCommand();

        // 一度実行してコンテキストを生成させる。
        AsyncMethodRunner.RunAsyncMethod(cmdlet, _ => PSTask.CompletedTask, this._testContext.CancellationToken);
        Assert.IsTrue(AsyncOperationContext.TryGet(cmdlet, out _));

        cmdlet.Dispose();

        // 基底クラスの Dispose が DisposeAsyncOperations 経由でコンテキストを CWT から外す。
        Assert.IsFalse(AsyncOperationContext.TryGet(cmdlet, out _));
    }

    [TestMethod]
    public void AsyncCmdlet_派生のDispose_boolがbase経由で呼ばれる()
    {
        var cmdlet = new DisposeProbeCommand();

        cmdlet.Dispose();

        Assert.IsTrue(cmdlet.Disposed, "派生クラスの Dispose(bool) が呼ばれていません。");
    }

    public AsyncCmdletTests(
        TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);

        this._testContext = testContext;
    }

    private readonly TestContext _testContext;

    private static Collection<PSObject> InvokeCommand<TCommand>(
        string verb,
        string noun)
        where TCommand : Cmdlet
    {
        var iss = InitialSessionState.CreateDefault2();

        iss.Commands.Add(new SessionStateCmdletEntry(
            $"{verb}-{noun}",
            typeof(TCommand),
            helpFileName: null));

        using var runspace = RunspaceFactory.CreateRunspace(iss);
        runspace.Open();

        using var shell = PowerShell.Create();
        shell.Runspace = runspace;
        shell.AddCommand($"{verb}-{noun}");

        var results = shell.Invoke();

        Assert.IsFalse(shell.HadErrors, "cmdlet 実行中にエラーが発生しました。");

        return results;
    }
}

/// <summary>各 await の後に現在のスレッドID を WriteObject する、AsyncCmdlet 版の検証用 cmdlet。</summary>
[Cmdlet(Verb, Noun)]
[UsedImplicitly]
public sealed class AsyncCmdletProbeCommand :
    AsyncCmdlet
{
    public const string Verb = "Test";

    public const string Noun = "AsyncCmdletProbe";

    protected override async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        this.WriteObject(Environment.CurrentManagedThreadId);

        await Task.Run(() => { }, cancellationToken);
        this.WriteObject(Environment.CurrentManagedThreadId);

        await Task.Delay(TimeSpan.Zero, cancellationToken);
        this.WriteObject(Environment.CurrentManagedThreadId);

        await Task.Yield();
        this.WriteObject(Environment.CurrentManagedThreadId);
    }
}

/// <summary>ProcessRecordAsync のみをオーバーライドし、Begin/End は既定実装のままにする cmdlet。</summary>
[Cmdlet(Verb, Noun)]
[UsedImplicitly]
public sealed class ProcessOnlyCommand :
    AsyncCmdlet
{
    public const string Verb = "Test";

    public const string Noun = "ProcessOnly";

    protected override PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        this.WriteObject("process");
        return PSTask.CompletedTask;
    }
}

/// <summary>全フェーズをオーバーライドし、実行順を出力する cmdlet。</summary>
[Cmdlet(Verb, Noun)]
[UsedImplicitly]
public sealed class AllPhasesCommand :
    AsyncCmdlet
{
    public const string Verb = "Test";

    public const string Noun = "AllPhases";

    protected override async PSTask BeginProcessingAsync(
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        this.WriteObject("begin");
    }

    protected override async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        this.WriteObject("process");
    }

    protected override async PSTask EndProcessingAsync(
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        this.WriteObject("end");
    }
}

#pragma warning disable PSA1005

/// <summary>派生クラスの Dispose(bool) が base.Dispose() 経由で呼ばれることを確認する cmdlet。</summary>
[UsedImplicitly]
internal sealed class DisposeProbeCommand :
    AsyncCmdlet
{
    public bool Disposed { get; private set; }

    protected override void Dispose(
        bool disposing)
    {
        this.Disposed = true;
        base.Dispose(disposing);
    }
}

#pragma warning restore
