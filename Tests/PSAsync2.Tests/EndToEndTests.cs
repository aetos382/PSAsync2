using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

/// <summary>
/// PowerShell ランタイムに実際に cmdlet をロードして動作させる E2E テスト。
/// 継続がパイプライン実行スレッドに戻ること (= WriteObject が安全に呼べること) を検証する。
/// </summary>
[TestClass]
public sealed class EndToEndTests
{
    [TestMethod]
    public void 全てのawait後の継続がパイプラインスレッドで実行される()
    {
        // cmdlet を Runspace に登録する。
        var iss = InitialSessionState.CreateDefault2();
        iss.Commands.Add(new SessionStateCmdletEntry(
            "Test-E2EProbe",
            typeof(EndToEndProbeCommand),
            helpFileName: null));

        Collection<PSObject> results;
        using (var runspace = RunspaceFactory.CreateRunspace(iss))
        {
            runspace.Open();

            using var shell = PowerShell.Create();
            shell.Runspace = runspace;
            shell.AddCommand("Test-E2EProbe");

            results = shell.Invoke();

            Assert.IsFalse(shell.HadErrors, "cmdlet 実行中にエラーが発生しました。");
        }

        var threadIds = results
            .Select(o => o.BaseObject)
            .OfType<int>()
            .ToList();

        Assert.IsGreaterThanOrEqualTo(4, threadIds.Count, $"出力が不足しています: {threadIds.Count} 件。");

        // 全ての出力 (各 await の後に WriteObject したスレッドID) が同一であること。
        var first = threadIds[0];
        foreach (var id in threadIds)
        {
            Assert.AreEqual(first, id, "await の後の継続が別スレッドで実行されました。");
        }
    }
}

/// <summary>
/// 各 await の後に現在のスレッドID を WriteObject する検証用 cmdlet。
/// </summary>
[Cmdlet(Verb, Noun)]
public sealed class EndToEndProbeCommand : Cmdlet
{
    private const string Verb = "Test";

    private const string Noun = "E2EProbe";

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        AsyncMethodRunner.RunAsyncMethod(this.ProcessRecordAsync);
    }

    private async PSTask ProcessRecordAsync(CancellationToken cancellationToken)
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
