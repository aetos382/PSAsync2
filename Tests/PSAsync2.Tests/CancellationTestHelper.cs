using System;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Tests;

/// <summary>
/// シナリオ固有のキャンセル トークンを使うテストで、テストの Timeout 安全網
/// (<see cref="TestContext.CancellationToken"/>) と結合して実行するためのヘルパー。
/// </summary>
internal static class CancellationTestHelper
{
    /// <summary>
    /// <paramref name="scenarioToken"/> と <paramref name="testTimeoutToken"/> を結合したトークンで
    /// <paramref name="action"/> を実行する。<see cref="OperationCanceledException"/> が発生した場合、
    /// 結合元のどちらが実際にキャンセルされたかを突き止め、そのソーストークンを指定した
    /// <see cref="OperationCanceledException"/> として一律に投げ直す(具象型は問わない)。
    /// これにより、testTimeoutToken 側が発火していれば意図したシナリオのキャンセルではなく
    /// 安全網タイムアウト(= 本当のハング)が原因だと後から判別でき、MSTest の
    /// CooperativeCancellation もタイムアウトとして正しく認識できる。
    /// </summary>
#pragma warning disable CA1068 // 性質の異なる CancellationToken を2つ受け取る設計のため、末尾はコールバックにする
    public static void RunLinked(
        CancellationToken scenarioToken,
        CancellationToken testTimeoutToken,
        Action<CancellationToken> action)
#pragma warning restore CA1068
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(scenarioToken, testTimeoutToken);

        try
        {
            action(linked.Token);
        }
        catch (OperationCanceledException ex)
        {
            var sourceToken = testTimeoutToken.IsCancellationRequested
                ? testTimeoutToken
                : scenarioToken;

            throw new OperationCanceledException(ex.Message, ex, sourceToken);
        }
    }
}
