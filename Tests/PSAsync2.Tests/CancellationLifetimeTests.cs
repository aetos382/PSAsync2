using System;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.Tests;

/// <summary>
/// キャンセルトークンの寿命と StopProcessing の呼ばれ方の関係を検証する。
/// </summary>
[TestClass]
public sealed class CancellationLifetimeTests
{
    /// <summary>
    /// 【穴A の再現】レコードごとに新しいトークンを作る (per-call 寿命) と、
    /// レコード間で StopProcessing が来てもキャンセルが伝わらず、次のレコードが走ってしまう。
    /// </summary>
    [TestMethod]
    public void PerCall寿命のトークンではレコード間のStopProcessingが失われる()
    {
        // レコード 1 は同期的に即完了する。このレコード用のトークン。
        using var record1Cts = new CancellationTokenSource();
        AsyncMethodRunner.RunAsyncMethod(_ => default, record1Cts.Token);

        // レコードの隙間に StopProcessing が来て、レコード 1 のトークンを Cancel したとみなす。
        record1Cts.Cancel();

        // レコード 2: 別のトークンが作られるため、直前のキャンセルは伝わらない。
        using var record2Cts = new CancellationTokenSource();
        var record2Reached = false;
        AsyncMethodRunner.RunAsyncMethod(
            async ct =>
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                record2Reached = true;
            },
            record2Cts.Token);

        // 穴A: レコード 2 は止まらずに完走してしまう。
        Assert.IsTrue(record2Reached);
    }

    /// <summary>
    /// 【あるべき挙動】CmdletCancellation (cmdlet 寿命) を全レコードで共有すれば、
    /// 一度の StopProcessing で進行中のレコードも以降のレコードもキャンセルされる。
    /// </summary>
    [TestMethod]
    public void Cmdlet寿命トークンなら以降のレコードもキャンセルされる()
    {
        using var lifetime = new CmdletCancellation();

        // レコード 1 は完了。
        AsyncMethodRunner.RunAsyncMethod(_ => default, lifetime.Token);

        // レコード間で StopProcessing。
        lifetime.Cancel();

        // レコード 2: 既にキャンセル済みのトークンなので走らずに抜ける。
        var record2Reached = false;
        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                async ct =>
                {
                    await Task.Yield();
                    ct.ThrowIfCancellationRequested();
                    record2Reached = true;
                },
                lifetime.Token);
        });

        Assert.IsFalse(record2Reached);
    }
}
