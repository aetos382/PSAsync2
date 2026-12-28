using System;
using System.Management.Automation.Provider;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

// CmdletProvider 対応 (object キー化した CWT と型付きオーバーロード) の検証。
// Cmdlet 版と同じ寿命所有・リンク結合・StopProcessing 連携が Provider でも成立することを確かめる。
[TestClass]
public sealed class CmdletProviderTests
{
    [TestMethod]
    public void 同一プロバイダーには同じコンテキストが返る()
    {
        var provider = new ProbeProvider();

        var first = AsyncOperationContext.GetOrCreate(provider);
        var second = AsyncOperationContext.GetOrCreate(provider);

        Assert.AreSame(first, second);
    }

    [TestMethod]
    public void プロバイダーとcmdletは同じCWT上で衝突しない()
    {
        var provider = new ProbeProvider();
        var cmdlet = new ProbeCommand();

        var providerContext = AsyncOperationContext.GetOrCreate(provider);
        var cmdletContext = AsyncOperationContext.GetOrCreate(cmdlet);

        Assert.AreNotSame(providerContext, cmdletContext);
    }

    [TestMethod]
    public void GetCancellationTokenはプロバイダー寿命の統合トークンを返す()
    {
        var provider = new ProbeProvider();

        var token = provider.GetCancellationToken();

        Assert.IsFalse(token.IsCancellationRequested);

        AsyncMethodRunner.StopAsyncMethods(provider);

        Assert.IsTrue(token.IsCancellationRequested);
    }

    // キャンセルされない限り自然完了しない疑似ワークロードなので無限待機にする。
    // 実際にハングした場合の安全網としてのみ Timeout を設定する。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void StopAsyncMethodsで進行中の操作が中断される()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var provider = new ProbeProvider();
        var reached = false;

        // Provider には PipelineStopToken が無いため、StopProcessing 相当を別スレッドから発火させる。
        _ = Task.Run(
            async () =>
            {
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                AsyncMethodRunner.StopAsyncMethods(provider);
            },
            testCancellationToken);

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                provider,
                async cancellationToken =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    reached = true;
                },
                testCancellationToken);
        });

        Assert.IsFalse(reached);
    }

    [TestMethod]
    public void 未実行プロバイダーへのStopAsyncMethodsは安全に無視される()
    {
        var provider = new ProbeProvider();

        AsyncMethodRunner.StopAsyncMethods(provider);

        Assert.IsFalse(AsyncOperationContext.TryGet(provider, out _));
    }

    [TestMethod]
    public void 値を返すRunAsyncMethodは結果を返す()
    {
        var provider = new ProbeProvider();

        var result = AsyncMethodRunner.RunAsyncMethod(
            provider,
            async _ =>
            {
                await Task.Yield();
                return true;
            },
            this._testContext.CancellationToken);

        Assert.IsTrue(result);
    }

    // キャンセルされない限り自然完了しない疑似ワークロードなので無限待機にする。
    // 実際にハングした場合の安全網としてのみ Timeout を設定する。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void 値を返すRunAsyncMethodでも進行中の操作が中断される()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var provider = new ProbeProvider();

        _ = Task.Run(
            async () =>
            {
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                AsyncMethodRunner.StopAsyncMethods(provider);
            },
            testCancellationToken);

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                provider,
                async cancellationToken =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return true;
                },
                testCancellationToken);
        });
    }

    private sealed class ProbeProvider : CmdletProvider
    {
    }

    private sealed class ProbeCommand : System.Management.Automation.Cmdlet
    {
    }

    public CmdletProviderTests(
        TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);

        this._testContext = testContext;
    }

    private readonly TestContext _testContext;
}
