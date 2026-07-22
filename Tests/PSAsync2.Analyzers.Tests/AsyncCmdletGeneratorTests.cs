using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// <see cref="AsyncCmdletGenerator" /> を手動ドライバで駆動するスモークテスト。
/// </summary>
/// <remarks>
/// 配線生成そのものは未実装のため、ここではジェネレーターがエラーなく走ることだけを確認する。
/// 生成内容の検証は実装が入り次第この土台の上に追加する（設計文書 §9.5）。
/// </remarks>
[TestClass]
public sealed class AsyncCmdletGeneratorTests
{
    [TestMethod]
    public void Generator_runs_without_errors_on_empty_source()
    {
        var compilation = RoslynTestHost.CreateCompilation("// empty");

        var result = RoslynTestHost.RunGenerator(
            new AsyncCmdletGenerator(),
            compilation);

        var generatorResult = result.Results.Single();

        Assert.IsNull(generatorResult.Exception);
        Assert.IsTrue(generatorResult.Diagnostics.IsEmpty);
    }
}
