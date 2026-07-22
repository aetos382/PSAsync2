#if NET

using System;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;

namespace PSAsync2.Tests;

[TestClass]
public sealed class PSTaskContextTests
{
    [TestMethod]
    public void 同一cmdletには同じコンテキストが返る()
    {
        var cmdlet = new ProbeCommand();

        var first = PSTaskContext.GetOrCreate(cmdlet);
        var second = PSTaskContext.GetOrCreate(cmdlet);

        Assert.AreSame(first, second);
    }

    [TestMethod]
    public void 別のcmdletには別のコンテキストが返る()
    {
        var a = PSTaskContext.GetOrCreate(new ProbeCommand());
        var b = PSTaskContext.GetOrCreate(new ProbeCommand());

        Assert.AreNotSame(a, b);
    }

    [TestMethod]
    public void 未実行のcmdletにはTryGetが失敗する()
    {
        var cmdlet = new ProbeCommand();

        Assert.IsFalse(PSTaskContext.TryGet(cmdlet, out var context));
        Assert.IsNull(context);
    }

    [TestMethod]
    public void GetOrCreate後はTryGetで同じものが得られる()
    {
        var cmdlet = new ProbeCommand();

        var created = PSTaskContext.GetOrCreate(cmdlet);

        Assert.IsTrue(PSTaskContext.TryGet(cmdlet, out var got));
        Assert.AreSame(created, got);
    }

    [TestMethod]
    public void StopAsyncMethodsで寿命トークンがキャンセルされる()
    {
        var cmdlet = new ProbeCommand();

        // まず一度実行してコンテキストを生成させる (StopAsyncMethods は無ければ何もしない)。
        AsyncMethodRunner.RunAsyncMethod(cmdlet, async _ => await Task.CompletedTask);

        Assert.IsTrue(PSTaskContext.TryGet(cmdlet, out var context));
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

        Assert.IsFalse(PSTaskContext.TryGet(cmdlet, out _));
    }

    [TestMethod]
    public void StopAsyncMethodsで進行中のレコードが中断される()
    {
        var cmdlet = new ProbeCommand();
        var reached = false;

        // StopProcessing を模し、別スレッドから少し遅れて停止する。
        _ = Task.Run(async () =>
        {
            await Task.Delay(50, CancellationToken.None);
            AsyncMethodRunner.StopAsyncMethods(cmdlet);
        });

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                cmdlet,
                async ct =>
                {
                    // 寿命トークンが結合されているので、StopAsyncMethods で ct が発火する。
                    await Task.Delay(10_000, ct);
                    reached = true;
                });
        });

        Assert.IsFalse(reached);
    }

    [TestMethod]
    public void ユーザートークンでも進行中のレコードが中断される()
    {
        var cmdlet = new ProbeCommand();
        using var userCts = new CancellationTokenSource();
        var reached = false;

        _ = Task.Run(async () =>
        {
            await Task.Delay(50, CancellationToken.None);
            userCts.Cancel();
        });

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                cmdlet,
                async ct =>
                {
                    // 寿命トークンと結合されたユーザートークンでも中断できること。
                    await Task.Delay(10_000, ct);
                    reached = true;
                },
                userCts.Token);
        });

        Assert.IsFalse(reached);
    }

    [TestMethod]
    public void 一度キャンセルすると以降のレコードも即座に中断される()
    {
        var cmdlet = new ProbeCommand();

        AsyncMethodRunner.StopAsyncMethods(cmdlet); // まだコンテキストが無いので効果なし
        AsyncMethodRunner.RunAsyncMethod(cmdlet, async _ => await Task.CompletedTask); // ここで生成
        AsyncMethodRunner.StopAsyncMethods(cmdlet); // 以降を止める

        var reached = false;

        Assert.Throws<OperationCanceledException>(() =>
        {
            AsyncMethodRunner.RunAsyncMethod(
                cmdlet,
                async ct =>
                {
                    await Task.Delay(10_000, ct);
                    reached = true;
                });
        });

        Assert.IsFalse(reached);
    }

    [TestMethod]
    public void LinkStopTokenで寿命トークンがキャンセルされる()
    {
        using var stopCts = new CancellationTokenSource();
        var context = PSTaskContext.GetOrCreate(new ProbeCommand());

        context.LinkStopToken(stopCts.Token);

        Assert.IsFalse(context.Token.IsCancellationRequested);

        stopCts.Cancel();

        Assert.IsTrue(context.Token.IsCancellationRequested);
    }

    [TestMethod]
    public void 既にキャンセル済みのトークンをLinkStopTokenすると即座にキャンセルされる()
    {
        using var stopCts = new CancellationTokenSource();
        stopCts.Cancel();

        var context = PSTaskContext.GetOrCreate(new ProbeCommand());

        context.LinkStopToken(stopCts.Token);

        Assert.IsTrue(context.Token.IsCancellationRequested);
    }

    [TestMethod]
    public void 既定トークンのLinkStopTokenは無視される()
    {
        var context = PSTaskContext.GetOrCreate(new ProbeCommand());

        // CanBeCanceled == false のトークンは登録しない (キャンセル源に影響しない)。
        context.LinkStopToken(default);

        Assert.IsFalse(context.Token.IsCancellationRequested);
    }

    [TestMethod]
    public void LinkStopTokenは二度目以降無視され最初のトークンだけが効く()
    {
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var context = PSTaskContext.GetOrCreate(new ProbeCommand());

        context.LinkStopToken(first.Token);
        context.LinkStopToken(second.Token); // 二度目は無視される

        // 二番目のトークンでは落ちない。
        second.Cancel();
        Assert.IsFalse(context.Token.IsCancellationRequested);

        // 最初のトークンでは落ちる。
        first.Cancel();
        Assert.IsTrue(context.Token.IsCancellationRequested);
    }

    private sealed class ProbeCommand : Cmdlet
    {
    }
}

#endif
