using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

[TestClass]
public sealed class AsyncOperationContextTests
{
    [TestMethod]
    public void 同一cmdletには同じコンテキストが返る()
    {
        var cmdlet = new ProbeCommand();

        var first = AsyncOperationContext.GetOrCreate(cmdlet);
        var second = AsyncOperationContext.GetOrCreate(cmdlet);

        Assert.AreSame(first, second);
    }

    [TestMethod]
    public void 別のcmdletには別のコンテキストが返る()
    {
        var a = AsyncOperationContext.GetOrCreate(new ProbeCommand());
        var b = AsyncOperationContext.GetOrCreate(new ProbeCommand());

        Assert.AreNotSame(a, b);
    }

    [TestMethod]
    public void 未実行のcmdletにはTryGetが失敗する()
    {
        var cmdlet = new ProbeCommand();

        Assert.IsFalse(AsyncOperationContext.TryGet(cmdlet, out var context));
        Assert.IsNull(context);
    }

    [TestMethod]
    public void GetOrCreate後はTryGetで同じものが得られる()
    {
        var cmdlet = new ProbeCommand();

        var created = AsyncOperationContext.GetOrCreate(cmdlet);

        Assert.IsTrue(AsyncOperationContext.TryGet(cmdlet, out var got));
        Assert.AreSame(created, got);
    }

    [TestMethod]
    public void StopAsyncMethodsで寿命トークンがキャンセルされる()
    {
        var cmdlet = new ProbeCommand();

        // まず一度実行してコンテキストを生成させる (StopAsyncMethods は無ければ何もしない)。
        AsyncMethodRunner.RunAsyncMethod(
            cmdlet,
            async _ => await Task.CompletedTask,
            this._testContext.CancellationToken);

        Assert.IsTrue(AsyncOperationContext.TryGet(cmdlet, out var context));
        Assert.IsFalse(context.Token.IsCancellationRequested);

        AsyncMethodRunner.StopAsyncMethods(cmdlet);

        Assert.IsTrue(context.Token.IsCancellationRequested);
    }

    [TestMethod]
    public void 未実行cmdletへのStopAsyncMethodsは安全に無視される()
    {
        var cmdlet = new ProbeCommand();

        // コンテキストが未生成でもクラッシュしないこと。
        AsyncMethodRunner.StopAsyncMethods(cmdlet);

        Assert.IsFalse(AsyncOperationContext.TryGet(cmdlet, out _));
    }

    // キャンセルされない限り自然完了しない疑似ワークロードなので無限待機にする。
    // 実際にハングした場合の安全網としてのみ Timeout を設定する。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void StopAsyncMethodsで進行中のレコードが中断される()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var cmdlet = new ProbeCommand();
        var reached = false;

        // StopProcessing を模し、別スレッドから少し遅れて停止する。
        _ = Task.Run(
            async () =>
            {
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                AsyncMethodRunner.StopAsyncMethods(cmdlet);
            },
            testCancellationToken);

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                cmdlet,
                async cancellationToken =>
                {
                    // 寿命トークンが結合されているので、StopAsyncMethods で ct が発火する。
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    reached = true;
                },
                testCancellationToken);
        });

        Assert.IsFalse(reached);
    }

    // キャンセルされない限り自然完了しない疑似ワークロードなので無限待機にする。
    // 実際にハングした場合の安全網としてのみ Timeout を設定する。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void ユーザートークンでも進行中のレコードが中断される()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var cmdlet = new ProbeCommand();
        using var userCts = new CancellationTokenSource();
        var reached = false;

        _ = Task.Run(
            async () =>
            {
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                await userCts.CancelAsync().ConfigureAwait(false);
            },
            testCancellationToken);

        Assert.Throws<OperationCanceledException>(() =>
        {
            CancellationTestHelper.RunLinked(userCts.Token, testCancellationToken, linkedToken =>
            {
                AsyncMethodRunner.RunAsyncMethod(
                    cmdlet,
                    async cancellationToken =>
                    {
                        // 寿命トークンと結合されたユーザートークンでも中断できること。
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                        reached = true;
                    },
                    linkedToken);
            });
        });

        Assert.IsFalse(reached);
    }

    // キャンセルされない限り自然完了しない疑似ワークロードなので無限待機にする。
    // 実際にハングした場合の安全網としてのみ Timeout を設定する。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void 一度キャンセルすると以降のレコードも即座に中断される()
    {
        var cmdlet = new ProbeCommand();

        AsyncMethodRunner.StopAsyncMethods(cmdlet); // まだコンテキストが無いので効果なし
        AsyncMethodRunner.RunAsyncMethod(
            cmdlet,
            async _ => await Task.CompletedTask,
            this._testContext.CancellationToken); // ここで生成
        AsyncMethodRunner.StopAsyncMethods(cmdlet); // 以降を止める

        var reached = false;

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                cmdlet,
                async cancellationToken =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    reached = true;
                },
                this._testContext.CancellationToken);
        });

        Assert.IsFalse(reached);
    }

    [TestMethod]
    public void DisposeForはコンテキストをCWTから外す()
    {
        var cmdlet = new ProbeCommand();

        AsyncOperationContext.GetOrCreate(cmdlet);
        Assert.IsTrue(AsyncOperationContext.TryGet(cmdlet, out _));

        AsyncOperationContext.DisposeFor(cmdlet);

        Assert.IsFalse(AsyncOperationContext.TryGet(cmdlet, out _));
    }

    [TestMethod]
    public void DisposeFor後のGetOrCreateは新しいコンテキストを返す()
    {
        var cmdlet = new ProbeCommand();

        var first = AsyncOperationContext.GetOrCreate(cmdlet);
        AsyncOperationContext.DisposeFor(cmdlet);
        var second = AsyncOperationContext.GetOrCreate(cmdlet);

        // 破棄で CWT から外れているため、再取得は破棄済みではない新しいコンテキスト。
        Assert.AreNotSame(first, second);
        Assert.IsFalse(second.Token.IsCancellationRequested);
    }

    [TestMethod]
    public void DisposeForは冪等で二度目以降は何もしない()
    {
        var cmdlet = new ProbeCommand();

        AsyncOperationContext.GetOrCreate(cmdlet);

        AsyncOperationContext.DisposeFor(cmdlet);
        AsyncOperationContext.DisposeFor(cmdlet); // 二度目は無害
    }

    [TestMethod]
    public void 未実行cmdletへのDisposeForは安全に無視される()
    {
        var cmdlet = new ProbeCommand();

        // コンテキストが未生成でもクラッシュしないこと。
        AsyncOperationContext.DisposeFor(cmdlet);

        Assert.IsFalse(AsyncOperationContext.TryGet(cmdlet, out _));
    }

    [TestMethod]
    public void 値を返すRunAsyncMethodは結果を返す()
    {
        var cmdlet = new ProbeCommand();

        var result = AsyncMethodRunner.RunAsyncMethod(
            cmdlet,
            async _ =>
            {
                await Task.Yield();
                return 42;
            },
            this._testContext.CancellationToken);

        Assert.AreEqual(42, result);
    }

    [TestMethod]
    public void 値を返すRunAsyncMethodは例外を呼び出し元へ再送出する()
    {
        var cmdlet = new ProbeCommand();

        Assert.Throws<InvalidOperationException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod<int>(
                cmdlet,
                async _ =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("boom");
                },
                this._testContext.CancellationToken);
        });
    }

    // キャンセルされない限り自然完了しない疑似ワークロードなので無限待機にする。
    // 実際にハングした場合の安全網としてのみ Timeout を設定する。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void 値を返すRunAsyncMethodでも進行中のレコードが中断される()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var cmdlet = new ProbeCommand();

        _ = Task.Run(
            async () =>
            {
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                AsyncMethodRunner.StopAsyncMethods(cmdlet);
            },
            testCancellationToken);

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                cmdlet,
                async cancellationToken =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return 1;
                },
                testCancellationToken);
        });
    }

    private sealed class ProbeCommand : Cmdlet
    {
    }

    public AsyncOperationContextTests(
        TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);

        this._testContext = testContext;
    }

    private readonly TestContext _testContext;
}
