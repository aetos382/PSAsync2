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

        AsyncMethodRunner.RunAsyncMethod(async _ =>
        {
            executed = true;
            await Task.CompletedTask;
        });

        Assert.IsTrue(executed);
    }

    [TestMethod]
    public void 継続が呼び出し元スレッドで実行される()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var threadIds = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(async _ =>
        {
            threadIds.Add(Environment.CurrentManagedThreadId);

            // スレッドプールで完了する標準 Task を await しても、
            // 継続はメインスレッド (呼び出し元) に戻ってくること。
            await Task.Run(() => { });
            threadIds.Add(Environment.CurrentManagedThreadId);

            await Task.Delay(10);
            threadIds.Add(Environment.CurrentManagedThreadId);
        });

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
            AsyncMethodRunner.RunAsyncMethod(async _ =>
            {
                await Task.Yield();
                throw new InvalidOperationException("boom");
            });
        });

        Assert.AreEqual("boom", ex.Message);
    }

    [TestMethod]
    public void 複数のawaitをまたいで順序どおり実行される()
    {
        var log = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(async _ =>
        {
            log.Add(1);
            await Task.Yield();
            log.Add(2);
            await Task.Delay(5);
            log.Add(3);
        });

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, log);
    }

    [TestMethod]
    public void ConfigureAwaitfalseでも継続が呼び出し元スレッドで実行される()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var threadIds = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(async _ =>
        {
            threadIds.Add(Environment.CurrentManagedThreadId);

            // うっかり ConfigureAwait(false) を付けても、継続はメインスレッドに戻ること。
            await Task.Run(() => { }).ConfigureAwait(false);
            threadIds.Add(Environment.CurrentManagedThreadId);

            await Task.Delay(10).ConfigureAwait(false);
            threadIds.Add(Environment.CurrentManagedThreadId);

            await Task.Yield();
            threadIds.Add(Environment.CurrentManagedThreadId);
        });

        foreach (var id in threadIds)
        {
            Assert.AreEqual(callerThreadId, id);
        }
    }

    [TestMethod]
    public void 協調的キャンセルで中断される()
    {
        using var cts = new System.Threading.CancellationTokenSource();
        var reached = false;

        Assert.ThrowsExactly<TaskCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                async ct =>
                {
                    cts.Cancel();
                    // ct を尊重する Delay。キャンセル済みなので即座に例外へ。
                    await Task.Delay(10_000, ct);
                    reached = true;
                },
                cts.Token);
        });

        Assert.IsFalse(reached);
    }

    [TestMethod]
    public void 別スレッドからのCancelで中断される()
    {
        var reached = false;

        using var cancellation = new CmdletCancellation();

        // StopProcessing を模し、別スレッドから少し遅れて Cancel する。
        _ = Task.Run(async () =>
        {
            await Task.Delay(50, CancellationToken.None);
            cancellation.Cancel();
        });

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                async _ =>
                {
                    // ct を無視して待つ。ポンプの Take がキャンセルで中断されること。
                    await Task.Delay(10_000, CancellationToken.None);
                    reached = true;
                },
                cancellation.Token);
        });

        Assert.IsFalse(reached);
    }
}
