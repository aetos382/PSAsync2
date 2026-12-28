using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

/// <summary>
/// <see cref="AsyncMethodRunner"/> 経由でポンプを回しつつ、ワーカースレッドから
/// <c>PostAsync</c> 相当 (出力 API の基盤) を検証する。ポンプは internal なので、
/// 実運用と同じく RunAsyncMethod の中でワーカーを起こして検証する。
/// </summary>
[TestClass]
public sealed class PSTaskPumpPostAsyncTests
{
    [TestMethod]
    public void ワーカーからのPostAsyncがメインスレッドで実行される()
    {
        var mainThreadId = Environment.CurrentManagedThreadId;
        var executionThreadIds = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(
            async cancellationToken =>
            {
                var pump = PSTaskPump.Current!;

                // ワーカースレッドから PostAsync し、その完了を待つ。
                await Task.Run(async () =>
                {
                    for (var i = 0; i < 3; i++)
                    {
                        await pump.PostAsync(
                            () => executionThreadIds.Add(Environment.CurrentManagedThreadId),
                            cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            },
            this._testContext.CancellationToken);

        Assert.HasCount(3, executionThreadIds);

        foreach (var id in executionThreadIds)
        {
            Assert.AreEqual(mainThreadId, id, "PostAsync の作業がメインスレッド以外で実行されました。");
        }
    }

    [TestMethod]
    public void 結果値を返すPostAsyncがメインスレッドの戻り値をワーカーへ返す()
    {
        var mainThreadId = Environment.CurrentManagedThreadId;
        var results = new List<int>();

        AsyncMethodRunner.RunAsyncMethod(
            async cancellationToken =>
            {
                var pump = PSTaskPump.Current!;

                await Task.Run(async () =>
                {
                    for (var i = 0; i < 3; i++)
                    {
                        // メインスレッドで現在のスレッド ID を計算し、その値をワーカーへ返す。
                        var value = await pump.PostAsync(
                            () => Environment.CurrentManagedThreadId,
                            cancellationToken).ConfigureAwait(false);

                        results.Add(value);
                    }
                }, cancellationToken);
            },
            this._testContext.CancellationToken);

        Assert.HasCount(3, results);

        foreach (var id in results)
        {
            Assert.AreEqual(mainThreadId, id, "PostAsync<T> の作業がメインスレッド以外で実行されました。");
        }
    }

    [TestMethod]
    public void PostAsyncのアクションが投げた例外がワーカーに伝播する()
    {
        Exception? captured = null;

        AsyncMethodRunner.RunAsyncMethod(
            async cancellationToken =>
            {
                var pump = PSTaskPump.Current!;

                await Task.Run(async () =>
                {
                    try
                    {
                        await pump.PostAsync(
                            () => throw new InvalidOperationException("boom"),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException ex)
                    {
                        captured = ex;
                    }
                }, cancellationToken);
            },
            this._testContext.CancellationToken);

        Assert.IsNotNull(captured);
        Assert.AreEqual("boom", captured.Message);
    }

    // 本来 Dispose で即座に叩き起こされるはずの Wait が本当にハングした場合の
    // 安全網としてのみ Timeout を設定する (CooperativeCancellation により
    // testCancellationToken 経由でキャンセルされ、Wait が例外を投げて失敗になる)。
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public void ポンプ破棄後のPostAsyncはキャンセルされてhangしない()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        var pump = PSTaskPump.Install();
        var pumpPostTask = pump.PostAsync(() => { }, CancellationToken.None);

        // ポンプを回さずに破棄する。積まれた作業は実行されないまま叩き起こされるべき。
        pump.Dispose();

        var ex = Assert.ThrowsExactly<AggregateException>(() => pumpPostTask.Wait(testCancellationToken));
        Assert.IsInstanceOfType<OperationCanceledException>(ex.InnerException);
        Assert.IsTrue(pumpPostTask.IsCanceled);
    }

    [TestMethod]
    public void 破棄済みポンプへのPostAsyncは即座にキャンセルされる()
    {
        var pump = PSTaskPump.Install();
        pump.Dispose();

        var task = pump.PostAsync(() => { }, CancellationToken.None);

        Assert.IsTrue(task.IsCanceled);
    }

    [TestMethod]
    public void 破棄時に未実行の複数PostAsyncが全て叩き起こされる()
    {
        var pump = PSTaskPump.Install();

        // ポンプを回さずに複数積む。いずれも実行されないまま破棄で叩き起こされるべき。
        var tasks = Enumerable
            .Range(0, 5)
            .Select(_ => pump.PostAsync(() => { }, CancellationToken.None))
            .ToArray();

        pump.Dispose();

        foreach (var task in tasks)
        {
            Assert.IsTrue(task.IsCanceled, "破棄時に未実行の PostAsync が叩き起こされませんでした。");
        }
    }

    [TestMethod]
    public void PostAsyncは自身のトークンで待機を解除できる()
    {
        var pump = PSTaskPump.Install();
        using var cts = new CancellationTokenSource();

        // ポンプを回さずに積んだ作業を、作業自身のトークンでキャンセルする。
        var task = pump.PostAsync(() => { }, cts.Token);

        cts.Cancel();

        Assert.IsTrue(task.IsCanceled, "PostAsync が自身のトークンで叩き起こされませんでした。");

        pump.Dispose();
    }

    public PSTaskPumpPostAsyncTests(
        TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);

        this._testContext = testContext;
    }

    private readonly TestContext _testContext;
}
