using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.Tests;

[TestClass]
public sealed class AsyncMethodRunnerTests
{
    [TestMethod]
    public void 同期的に完了するメソッドが実行される()
    {
        var executed = false;

        AsyncMethodRunner.RunAsyncMethod(
            async _ =>
            {
                executed = true;
                await Task.CompletedTask;
            },
            this._testContext.CancellationToken);

        Assert.IsTrue(executed);
    }

    [TestMethod]
    public void 継続が呼び出し元スレッドで実行される()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var threadIds = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(
            async cancellationToken =>
            {
                threadIds.Add(Environment.CurrentManagedThreadId);

                // スレッドプールで完了する標準 Task を await しても、
                // 継続はメインスレッド (呼び出し元) に戻ってくること。
                await Task.Run(() => { }, cancellationToken);
                threadIds.Add(Environment.CurrentManagedThreadId);

                await Task.Delay(TimeSpan.Zero, cancellationToken);
                threadIds.Add(Environment.CurrentManagedThreadId);
            },
            this._testContext.CancellationToken);

        foreach (var id in threadIds)
        {
            Assert.AreEqual(callerThreadId, id);
        }
    }

    [TestMethod]
    public void 例外が呼び出し元に伝播する()
    {
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                async _ =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("boom");
                },
                this._testContext.CancellationToken);
        });

        Assert.AreEqual("boom", ex.Message);
    }

    [TestMethod]
    public void 複数のawaitをまたいで順序どおり実行される()
    {
        var log = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(
            async cancellationToken =>
            {
                log.Add(1);
                await Task.Yield();
                log.Add(2);
                await Task.Delay(TimeSpan.Zero, cancellationToken);
                log.Add(3);
            },
            this._testContext.CancellationToken);

        Assert.AreSequenceEqual([1, 2, 3], log);
    }

    [TestMethod]
    public void ConfigureAwaitfalseでも継続が呼び出し元スレッドで実行される()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var threadIds = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(
            async cancellationToken =>
            {
                threadIds.Add(Environment.CurrentManagedThreadId);

#pragma warning disable PSA1004

                // うっかり ConfigureAwait(false) を付けても、継続はメインスレッドに戻ること。
                await Task.Run(() => { }, cancellationToken).ConfigureAwait(false);
                threadIds.Add(Environment.CurrentManagedThreadId);

                await Task.Delay(TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                threadIds.Add(Environment.CurrentManagedThreadId);

                await Task.Yield();
                threadIds.Add(Environment.CurrentManagedThreadId);

#pragma warning restore
            },
            this._testContext.CancellationToken);

        foreach (var id in threadIds)
        {
            Assert.AreEqual(callerThreadId, id);
        }
    }

    // キャンセルされない限り自然完了しない疑似ワークロードなので無限待機にする。
    // 実際にハングした場合の安全網としてのみ Timeout を設定する。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void 協調的キャンセルで中断される()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        using var cts = new CancellationTokenSource();
        var reached = false;

        Assert.Throws<OperationCanceledException>(() =>
        {
            CancellationTestHelper.RunLinked(cts.Token, testCancellationToken, linkedToken =>
            {
                AsyncMethodRunner.RunAsyncMethod(
                    async cancellationToken =>
                    {
#if NET8_0_OR_GREATER
                        await cts.CancelAsync();
#else
                        cts.Cancel();
#endif

                        // cancellationToken を尊重する Delay。キャンセル済みなので即座に例外へ。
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
    public void 別スレッドからのCancelで中断される()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var reached = false;

        using var cts = new CancellationTokenSource();

        // StopProcessing を模し、別スレッドから少し遅れて Cancel する。
        _ = Task.Run(
            async () =>
            {
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
#if NET8_0_OR_GREATER
                await cts.CancelAsync().ConfigureAwait(false);
#else
                cts.Cancel();
#endif
            },
            testCancellationToken);

        Assert.Throws<OperationCanceledException>(() =>
        {
            CancellationTestHelper.RunLinked(cts.Token, testCancellationToken, linkedToken =>
            {
                AsyncMethodRunner.RunAsyncMethod(
                    async _ =>
                    {
                        // ct を無視して待つ。ポンプの Take がキャンセルで中断されること。
                        await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
                        reached = true;
                    },
                    linkedToken);
            });
        });

        Assert.IsFalse(reached);
    }

    public AsyncMethodRunnerTests(
        TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);

        this._testContext = testContext;
    }

    private readonly TestContext _testContext;
}
