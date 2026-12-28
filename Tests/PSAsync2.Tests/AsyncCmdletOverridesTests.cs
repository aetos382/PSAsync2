using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

/// <summary>
/// <see cref="AsyncCmdletOverrides"/> のオーバーライド判定を検証する。PowerShell ランタイムに依存しない
/// リフレクションのみのロジックなので、全ターゲットフレームワークで実行する。
/// </summary>
[TestClass]
public sealed class AsyncCmdletOverridesTests
{
    [TestMethod]
    public void 何もオーバーライドしなければ全フェーズがfalse()
    {
        var overrides = AsyncCmdletOverrides.For(typeof(NoOverrideCmdlet));

        Assert.IsFalse(overrides.BeginProcessing);
        Assert.IsFalse(overrides.ProcessRecord);
        Assert.IsFalse(overrides.EndProcessing);
    }

    [TestMethod]
    public void オーバーライドしたフェーズだけがtrueになる()
    {
        var overrides = AsyncCmdletOverrides.For(typeof(ProcessOnlyOverrideCmdlet));

        Assert.IsFalse(overrides.BeginProcessing);
        Assert.IsTrue(overrides.ProcessRecord);
        Assert.IsFalse(overrides.EndProcessing);
    }

    [TestMethod]
    public void 全フェーズをオーバーライドすると全てtrueになる()
    {
        var overrides = AsyncCmdletOverrides.For(typeof(AllOverrideCmdlet));

        Assert.IsTrue(overrides.BeginProcessing);
        Assert.IsTrue(overrides.ProcessRecord);
        Assert.IsTrue(overrides.EndProcessing);
    }

    [TestMethod]
    public void 同じ型に対しては同一インスタンスがキャッシュされる()
    {
        var first = AsyncCmdletOverrides.For(typeof(AllOverrideCmdlet));
        var second = AsyncCmdletOverrides.For(typeof(AllOverrideCmdlet));

        Assert.AreSame(first, second);
    }

#pragma warning disable CA1812

#pragma warning disable PSA1005
    private sealed class NoOverrideCmdlet : AsyncCmdlet;
#pragma warning restore PSA1005

    private sealed class ProcessOnlyOverrideCmdlet :
        AsyncCmdlet
    {
        protected override PSTask ProcessRecordAsync(
            CancellationToken cancellationToken)
        {
            return PSTask.CompletedTask;
        }
    }

    private sealed class AllOverrideCmdlet :
        AsyncCmdlet
    {
        protected override PSTask BeginProcessingAsync(
            CancellationToken cancellationToken)
        {
            return PSTask.CompletedTask;
        }

        protected override PSTask ProcessRecordAsync(
            CancellationToken cancellationToken)
        {
            return PSTask.CompletedTask;
        }

        protected override PSTask EndProcessingAsync(
            CancellationToken cancellationToken)
        {
            return PSTask.CompletedTask;
        }
    }
#pragma warning restore
}
