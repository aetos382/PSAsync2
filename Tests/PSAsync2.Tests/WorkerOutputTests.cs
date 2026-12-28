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
/// ワーカースレッド直からの出力 API (<see cref="CmdletOutputExtensions"/>) の E2E テスト。
/// 複数ワーカーを並行に立て、各ワーカーが <c>WriteObjectAsync</c> で出力しても、全ての出力が
/// 取りこぼしなくパイプラインに届くことを検証する (design.md §8.4 の「並行 fan-out + ストリーム出力」)。
/// </summary>
/// <remarks>
/// PowerShell はパイプラインスレッド以外からの <c>WriteObject</c> を例外で拒否する。したがって
/// 「エラー無く N 件の出力が届く」こと自体が、出力アクションがパイプラインスレッドで実行された証拠になる
/// (アクションが実行されたスレッドの同一性そのものは <c>PSTaskPumpPostAsyncTests</c> で別途実証済み)。
/// </remarks>
[TestClass]
public sealed class WorkerOutputTests
{
    [TestMethod]
    public void 並行ワーカーからのWriteObjectAsyncが取りこぼしなくパイプラインに届く()
    {
        var iss = InitialSessionState.CreateDefault2();

        iss.Commands.Add(new SessionStateCmdletEntry(
            "Test-WorkerOutput",
            typeof(WorkerOutputProbeCommand),
            helpFileName: null));

        Collection<PSObject> results;

        using (var runspace = RunspaceFactory.CreateRunspace(iss))
        {
            runspace.Open();

            using var shell = PowerShell.Create();
            shell.Runspace = runspace;
            shell.AddCommand("Test-WorkerOutput");

            results = shell.Invoke();

            Assert.IsFalse(shell.HadErrors, "cmdlet 実行中にエラーが発生しました。");
        }

        var outputs = results
            .Select(o => o.BaseObject)
            .OfType<int>()
            .OrderBy(static i => i)
            .ToList();

        // ワーカー数 × ステップ数 の出力が、取りこぼし・重複なく届いていること。
        var expected = Enumerable
            .Range(0, WorkerOutputProbeCommand.Workers)
            .SelectMany(w => Enumerable.Repeat(w, WorkerOutputProbeCommand.Steps))
            .OrderBy(static i => i)
            .ToList();

        Assert.AreSequenceEqual(expected, outputs, "出力に取りこぼしまたは重複があります。");
    }

    [TestMethod]
    public void ワーカーからのShouldProcessAsyncがWhatIfで拒否される()
    {
        var iss = InitialSessionState.CreateDefault2();

        iss.Commands.Add(new SessionStateCmdletEntry(
            "Test-WorkerShouldProcess",
            typeof(WorkerShouldProcessProbeCommand),
            helpFileName: null));

        Collection<PSObject> results;

        using (var runspace = RunspaceFactory.CreateRunspace(iss))
        {
            runspace.Open();

            using var shell = PowerShell.Create();
            shell.Runspace = runspace;
            shell.AddCommand("Test-WorkerShouldProcess").AddParameter("WhatIf");

            results = shell.Invoke();

            Assert.IsFalse(shell.HadErrors, "cmdlet 実行中にエラーが発生しました。");
        }

        var result = results
            .Select(static o => o.BaseObject)
            .OfType<ShouldProcessResult>()
            .Single();

        Assert.IsFalse(result.ShouldProcess, "-WhatIf 指定時に ShouldProcessAsync が続行を許可しました。");
        Assert.AreEqual(ShouldProcessReason.WhatIf, result.Reason, "拒否理由が WhatIf ではありません。");
    }

    [TestMethod]
    public void ワーカーからのShouldContinueAsyncがYesToAllを項目間で引き継ぐ()
    {
        var iss = InitialSessionState.CreateDefault2();

        iss.Commands.Add(new SessionStateCmdletEntry(
            "Test-WorkerShouldContinue",
            typeof(WorkerShouldContinueProbeCommand),
            helpFileName: null));

        Collection<PSObject> results;

        using (var runspace = RunspaceFactory.CreateRunspace(iss))
        {
            runspace.Open();

            using var shell = PowerShell.Create();
            shell.Runspace = runspace;
            shell.AddCommand("Test-WorkerShouldContinue");

            results = shell.Invoke();

            Assert.IsFalse(shell.HadErrors, "cmdlet 実行中にエラーが発生しました。");
        }

        var answers = results
            .Select(static o => o.BaseObject)
            .OfType<bool>()
            .ToList();

        // YesToAll を立てた context を渡し回しているので、ホスト対話なしで全項目が続行される。
        Assert.HasCount(WorkerShouldContinueProbeCommand.Items, answers);
        Assert.IsTrue(answers.All(static a => a), "YesToAll の状態が項目間で引き継がれていません。");
    }

    [TestMethod]
    public void ワーカーからのWriteInformationAsyncが情報ストリームに届く()
    {
        var iss = InitialSessionState.CreateDefault2();

        iss.Commands.Add(new SessionStateCmdletEntry(
            "Test-WorkerInformation",
            typeof(WorkerInformationProbeCommand),
            helpFileName: null));

        using var runspace = RunspaceFactory.CreateRunspace(iss);
        runspace.Open();

        using var shell = PowerShell.Create();
        shell.Runspace = runspace;
        shell.AddCommand("Test-WorkerInformation");

        shell.Invoke();

        Assert.IsFalse(shell.HadErrors, "cmdlet 実行中にエラーが発生しました。");

        var messages = shell.Streams.Information
            .Select(static record => record.MessageData)
            .OfType<int>()
            .OrderBy(static i => i)
            .ToList();

        var expected = Enumerable
            .Range(0, WorkerInformationProbeCommand.Steps)
            .ToList();

        Assert.AreSequenceEqual(expected, messages, "情報ストリームに取りこぼしまたは重複があります。");

        var tagged = shell.Streams.Information
            .Where(static record => record.Tags.Contains(WorkerInformationProbeCommand.Tag))
            .ToList();

        Assert.HasCount(
            WorkerInformationProbeCommand.Steps,
            tagged,
            "付与したタグが全ての情報レコードに反映されていません。");
    }
}

/// <summary>
/// ワーカースレッドから <see cref="CmdletOutputExtensions.WriteInformationAsync(Cmdlet, object?, string[], CancellationToken)"/>
/// で情報ストリームに出力する検証用 cmdlet。ワーカー直の <c>WriteInformation</c> は PowerShell に拒否されるため、
/// エラー無く全レコードが情報ストリームに届くこと自体が出力の元スレッド保証を意味する。
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "WorkerInformation")]
public sealed class WorkerInformationProbeCommand :
    Cmdlet
{
    public const int Steps = 8;

    public const string Tag = "PSAsync2Test";

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        this.RunAsyncMethod(this.ProcessRecordAsync);
    }

    private async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        await Task.Run(
            async () =>
            {
                for (var step = 0; step < Steps; step++)
                {
                    await this.WriteInformationAsync(step, [Tag], cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken);
    }
}

/// <summary>
/// 複数ワーカーを <see cref="Task.Run(Action)"/> で並行に立て、各ワーカーが自分のインデックスを
/// <see cref="CmdletOutputExtensions.WriteObjectAsync(Cmdlet, object?, CancellationToken)"/> で
/// 出力する検証用 cmdlet。ワーカー直から <c>WriteObject</c> を呼ぶと PowerShell に拒否されるため、
/// この cmdlet がエラー無く完走すること自体が出力の元スレッド保証を意味する。
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "WorkerOutput")]
public sealed class WorkerOutputProbeCommand :
    Cmdlet
{
    public const int Workers = 4;

    public const int Steps = 5;

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        this.RunAsyncMethod(this.ProcessRecordAsync);
    }

    private async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        var workers = Enumerable
            .Range(0, Workers)
            .Select(worker => Task.Run(
                async () =>
                {
                    for (var step = 0; step < Steps; step++)
                    {
                        await this.WriteObjectAsync(worker, cancellationToken).ConfigureAwait(false);
                    }
                },
                cancellationToken));

        await Task.WhenAll(workers);
    }
}

/// <summary>
/// ワーカースレッドから <see cref="CmdletOutputExtensions.ShouldProcessAsync(Cmdlet, string, string, string, CancellationToken)"/>
/// を呼び、その結果 (<see cref="ShouldProcessResult"/>) をパイプラインへ出力する検証用 cmdlet。
/// <c>-WhatIf</c> 付きで呼ぶと続行が拒否され、理由が <see cref="ShouldProcessReason.WhatIf"/> になることを検証する。
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "WorkerShouldProcess", SupportsShouldProcess = true)]
public sealed class WorkerShouldProcessProbeCommand :
    Cmdlet
{
    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        this.RunAsyncMethod(this.ProcessRecordAsync);
    }

    private async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        var result = await Task.Run(
            async () => await this
                .ShouldProcessAsync("対象アイテム", "警告", "確認", cancellationToken)
                .ConfigureAwait(false),
            cancellationToken);

        // 元スレッド保証があるので、await の継続 (メインスレッド) からそのまま WriteObject できる。
        this.WriteObject(result);
    }
}

/// <summary>
/// ワーカースレッドから複数項目に対して
/// <see cref="CmdletOutputExtensions.ShouldContinueAsync(Cmdlet, string, string, ShouldContinueContext, CancellationToken)"/>
/// を呼ぶ検証用 cmdlet。<see cref="ShouldContinueContext.YesToAll"/> を事前に立てた context を渡し回すことで、
/// ホスト対話なしで全項目が続行される (「すべてにはい」の状態が項目間で引き継がれる) ことを検証する。
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "WorkerShouldContinue")]
public sealed class WorkerShouldContinueProbeCommand :
    Cmdlet
{
    public const int Items = 4;

    /// <inheritdoc />
    protected override void ProcessRecord()
    {
        this.RunAsyncMethod(this.ProcessRecordAsync);
    }

    private async PSTask ProcessRecordAsync(
        CancellationToken cancellationToken)
    {
        // YesToAll を立てておけば ShouldContinue はホストに問い合わせず即座に true を返す。
        // これにより非対話の runspace でも「続行が引き継がれる」ことを検証できる。
        var context = new ShouldContinueContext { YesToAll = true };

        var answers = await Task.Run(
            async () =>
            {
                var results = new bool[Items];

                for (var i = 0; i < Items; i++)
                {
                    results[i] = await this.ShouldContinueAsync(
                        $"項目 {i} を続行しますか?",
                        "確認",
                        context,
                        cancellationToken).ConfigureAwait(false);
                }

                return results;
            },
            cancellationToken);

        foreach (var answer in answers)
        {
            this.WriteObject(answer);
        }
    }
}
