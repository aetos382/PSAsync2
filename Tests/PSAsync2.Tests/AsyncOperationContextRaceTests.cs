#if NET

using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.Tests;

/// <summary>
/// <see cref="AsyncOperationContext"/> の Cancel / Dispose 直列化 (StopProcessing / Dispose レース対策) を検証する。
/// PowerShell は StopProcessing をワーカースレッドで呼び、その完了を待たず Dispose を呼びうるため、
/// <see cref="CancellationTokenSource"/> の「Dispose を他操作と並行させない」契約を満たす必要がある。
/// </summary>
[TestClass]
public sealed class AsyncOperationContextRaceTests
{
    [TestMethod]
    public void Dispose後のCancelは安全に無視される()
    {
        var context = AsyncOperationContext.GetOrCreate(new ProbeCommand());

        context.Dispose();

        // ワーカースレッド (StopProcessing) が遅れて Cancel してもクラッシュしないこと。
        context.Cancel();
    }

    [TestMethod]
    public void Cancel実行中のDisposeはCancel完了を待つ()
    {
        var testCancellationToken = this._testContext.CancellationToken;
        var context = AsyncOperationContext.GetOrCreate(new ProbeCommand());

        using var callbackEntered = new ManualResetEventSlim();
        using var allowCallbackToFinish = new ManualResetEventSlim();

        var callbackCompleted = false;

        // Cancel() が同期的に呼び出すコールバックを登録する。
        // このコールバックが走っている間 = StopProcessing 実行中を模す。
        context.Token.Register(() =>
        {
            callbackEntered.Set();
            allowCallbackToFinish.Wait(testCancellationToken);
            Thread.Sleep(20);
            callbackCompleted = true;
        });

        var worker = Task.Run(context.Cancel, testCancellationToken);

        callbackEntered.Wait(testCancellationToken);

        // StopProcessing (Cancel コールバック) が進行中のまま Dispose を走らせる。
        var disposeThread = new Thread(context.Dispose);
        disposeThread.Start();

        // Dispose が Cancel の完了を待って直列化されること。少し待っても
        // Dispose は返らず、コールバックはまだ完了していないはず。
        Assert.IsFalse(disposeThread.Join(50));
        Assert.IsFalse(callbackCompleted);

        // コールバックを解放すると Cancel が完了し、続いて Dispose も完了する。
        allowCallbackToFinish.Set();
        Assert.IsTrue(disposeThread.Join(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(callbackCompleted);

        worker.GetAwaiter().GetResult();
    }

    [TestMethod]
    public void CancelとDisposeの並行実行がクラッシュしない()
    {
        var testCancellationToken = this._testContext.CancellationToken;

        // StopProcessing (ワーカースレッド) の Cancel と、
        // メインスレッドの Dispose が並行しても破綻しないことを反復検証する。
        for (var i = 0; i < 5000; i++)
        {
            var context = AsyncOperationContext.GetOrCreate(new ProbeCommand());

            // Take(ct) と同様に WaitHandle を確保させ、Cancel/Dispose のレースを起こしやすくする。
            _ = context.Token.WaitHandle;

            using var barrier = new Barrier(2);

            var worker = Task.Run(
                () =>
                {
                    barrier.SignalAndWait(testCancellationToken);
                    context.Cancel();
                },
                testCancellationToken);

            barrier.SignalAndWait(testCancellationToken);
            context.Dispose();

            worker.GetAwaiter().GetResult();
        }
    }

    private sealed class ProbeCommand : Cmdlet
    {
    }

    public AsyncOperationContextRaceTests(
        TestContext testContext)
    {
        ArgumentNullException.ThrowIfNull(testContext);

        this._testContext = testContext;
    }

    private readonly TestContext _testContext;
}

#endif
