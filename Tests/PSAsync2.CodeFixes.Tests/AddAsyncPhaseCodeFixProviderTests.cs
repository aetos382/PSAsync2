using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes.Tests;

/// <summary>
/// <see cref="AddAsyncPhaseCodeFixProvider" /> が PSA1012 に対して <c>{Phase}Async</c> の雛形を追加することを検証する。
/// </summary>
/// <remarks>
/// PSA1012 は <see cref="DiagnosticSeverity.Hidden" /> だが、<see cref="CodeFixTestHost" /> は
/// <c>GetAnalyzerDiagnosticsAsync</c> の結果へ直接 <c>RegisterCodeFixesAsync</c> を掛けるので、IDE 側の可視性判定を
/// 挟まずに検証できる。<b>Hidden の診断にも CodeFix が登録されること自体がここでの主眼の 1 つ。</b>
/// ただし「実際に IDE の電球へ並ぶ」ことはこの経路では確認できないため、そこは手動検証に残る (設計文書 §9.4)。
/// </remarks>
[TestClass]
public sealed class AddAsyncPhaseCodeFixProviderTests
{
    [TestMethod]
    public async Task 欠けているフェーズの雛形を追加する()
    {
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        var fixedSource = await ApplyAsync(source, "BeginProcessingAsync").ConfigureAwait(false);

        // using が無いソースなので、Simplifier は名前空間を落とせず修飾付きのまま残す。
        // async を付けないこと (IDE0390 を立てないため) もこの実文字列で固定している。
        Assert.Contains(
            """
                private PSAsync2.PSTask BeginProcessingAsync(System.Threading.CancellationToken cancellationToken)
                {
                    throw new System.NotImplementedException();
                }
            """,
            fixedSource,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 既にあるフェーズより前のフェーズはその手前に入る()
    {
        // 挿入位置はフェーズの実行順に合わせる。ProcessRecordAsync だけがある型に BeginProcessingAsync を
        // 足すなら、末尾ではなく ProcessRecordAsync の手前。
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        var fixedSource = await ApplyAsync(source, "BeginProcessingAsync").ConfigureAwait(false);

        Assert.Contains(
            """
                private PSAsync2.PSTask BeginProcessingAsync(System.Threading.CancellationToken cancellationToken)
                {
                    throw new System.NotImplementedException();
                }

                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            """,
            fixedSource,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 既にあるフェーズより後のフェーズはその後ろに入る()
    {
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        var fixedSource = await ApplyAsync(source, "EndProcessingAsync").ConfigureAwait(false);

        Assert.Contains(
            """
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;

                private PSAsync2.PSTask EndProcessingAsync(System.Threading.CancellationToken cancellationToken)
            """,
            fixedSource,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 手書きの同期フェーズも並び順の目印にする()
    {
        // 同期版しか無いフェーズも実行順の目印にする。手書き ProcessRecord() がある型に
        // BeginProcessingAsync を足すなら、その手前。
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                protected override void ProcessRecord()
                {
                }
            }
            """;

        var fixedSource = await ApplyAsync(source, "BeginProcessingAsync").ConfigureAwait(false);

        Assert.Contains(
            """
                private PSAsync2.PSTask BeginProcessingAsync(System.Threading.CancellationToken cancellationToken)
                {
                    throw new System.NotImplementedException();
                }

                protected override void ProcessRecord()
            """,
            fixedSource,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task フェーズ以外のメンバは並び順の目印にしない()
    {
        // フェーズと無関係なメンバを目印にすると、雛形がその手前に割り込んで既存の並びを乱す。
        // 目印はフェーズのメソッドだけなので、後のフェーズが無ければ雛形は末尾に付く。
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                private void Helper()
                {
                }
            }
            """;

        var fixedSource = await ApplyAsync(source, "EndProcessingAsync").ConfigureAwait(false);

        Assert.Contains(
            """
                private void Helper()
                {
                }

                private PSAsync2.PSTask EndProcessingAsync(System.Threading.CancellationToken cancellationToken)
            """,
            fixedSource,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task usingがあるソースでは短縮名で追加する()
    {
        // Simplifier の後処理がファイルの using に応じて名前を短縮することの確認。
        var source = MarkerAttributeFramework.Source + """

            namespace App
            {
                using System;
                using System.Threading;
                using System.Management.Automation;
                using PSAsync2;

                [AsyncCmdlet]
                public partial class C : Cmdlet
                {
                    PSTask ProcessRecordAsync(CancellationToken ct) => default;
                }
            }
            """;

        var fixedSource = await ApplyAsync(source, "EndProcessingAsync").ConfigureAwait(false);

        Assert.Contains(
            """
                    private PSTask EndProcessingAsync(CancellationToken cancellationToken)
                    {
                        throw new NotImplementedException();
                    }
            """,
            fixedSource,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task フェーズごとに別のアクションが登録されタイトルで区別できる()
    {
        // 3 件が同時に電球へ並ぶため、どのフェーズの雛形かがタイトルで判る必要がある。
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
            }
            """;

        var titles = await CodeFixTestHost.GetCodeFixTitlesAsync(
            source,
            new AsyncCmdletAnalyzer(),
            new AddAsyncPhaseCodeFixProvider(),
            DiagnosticIds.AsyncPhaseNotDeclared).ConfigureAwait(false);

        Assert.HasCount(3, titles);
        Assert.HasCount(3, titles.Distinct());

        foreach (var asyncMethodName in new[] { "BeginProcessingAsync", "ProcessRecordAsync", "EndProcessingAsync" })
        {
            Assert.IsTrue(
                titles.Any(title => title.Contains(asyncMethodName, StringComparison.Ordinal)),
                $"{asyncMethodName} を指すタイトルが無い。登録されたのは: " + string.Join("; ", titles));
        }
    }

    /// <summary>
    /// <paramref name="source" /> の PSA1012 のうち <paramref name="asyncMethodName" /> のフェーズに対する CodeFix を
    /// 適用した結果を返す。
    /// </summary>
    /// <remarks>
    /// PSA1012 は 1 つの型に最大 3 件付くので ID では目的の 1 件を選べない。診断が CodeFix へ渡すのと同じ
    /// <c>AsyncMethodName</c> プロパティで選ぶ (ローカライズで変わるメッセージ文字列は見ない)。
    /// </remarks>
    private static Task<string> ApplyAsync(
        string source,
        string asyncMethodName)
    {
        return CodeFixTestHost.ApplyCodeFixAsync(
            source,
            new AsyncCmdletAnalyzer(),
            new AddAsyncPhaseCodeFixProvider(),
            d => d.Id == DiagnosticIds.AsyncPhaseNotDeclared &&
                d.Properties.TryGetValue(AsyncCmdletAnalyzer.AsyncMethodNameProperty, out var name) &&
                name == asyncMethodName,
            $"{DiagnosticIds.AsyncPhaseNotDeclared} ({asyncMethodName})");
    }
}
