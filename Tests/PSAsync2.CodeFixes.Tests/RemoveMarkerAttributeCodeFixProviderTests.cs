using System;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes.Tests;

/// <summary>
/// <see cref="RemoveMarkerAttributeCodeFixProvider" /> が PSA1010 / PSA1011 に対して、何も生成していない
/// マーカー属性を削除することを検証する。
/// </summary>
[TestClass]
public sealed class RemoveMarkerAttributeCodeFixProviderTests
{
    [TestMethod]
    public async Task 単独の属性リストなら空の角括弧を残さずに消す()
    {
        // AttributeSyntax だけを消すと空の [] が残って構文エラーになる。リスト内の属性が 1 つなら
        // AttributeList ごと消す分岐が要る。
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                protected override void BeginProcessing() { }

                protected override void ProcessRecord() { }

                protected override void EndProcessing() { }
            }
            """;

        var fixedTarget = MarkerAttributeFramework.TargetOf(
            await ApplyAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared).ConfigureAwait(false));

        Assert.DoesNotContain("AsyncCmdlet", fixedTarget, StringComparison.Ordinal);
        Assert.DoesNotContain("[]", fixedTarget, StringComparison.Ordinal);
        Assert.Contains("public partial class C : System.Management.Automation.Cmdlet", fixedTarget, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 同じ角括弧に並ぶ他の属性は残す()
    {
        var source = MarkerAttributeFramework.Source + """

            [System.Management.Automation.Cmdlet("Get", "Foo"), PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                protected override void BeginProcessing() { }

                protected override void ProcessRecord() { }

                protected override void EndProcessing() { }
            }
            """;

        var fixedTarget = MarkerAttributeFramework.TargetOf(
            await ApplyAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared).ConfigureAwait(false));

        Assert.Contains(@"[System.Management.Automation.Cmdlet(""Get"", ""Foo"")]", fixedTarget, StringComparison.Ordinal);
        Assert.DoesNotContain("AsyncCmdlet", fixedTarget, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 属性リストごと消しても直前のコメントは残る()
    {
        // 属性が宣言の先頭にあるとき、その上の doc コメントは属性リストの先頭トリビアとして付いている。
        // AttributeList を既定の方法で消すと先頭トリビアも一緒に落ちて、利用者の書いたコメントが黙って消える。
        var source = MarkerAttributeFramework.Source + """

            /// <summary>
            /// 何かを取得する。
            /// </summary>
            [PSAsync2.AsyncCmdlet]
            public partial class C : System.Management.Automation.Cmdlet
            {
                protected override void ProcessRecord() { }
            }
            """;

        var fixedTarget = MarkerAttributeFramework.TargetOf(
            await ApplyAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared).ConfigureAwait(false));

        Assert.DoesNotContain("AsyncCmdlet", fixedTarget, StringComparison.Ordinal);
        Assert.Contains("/// 何かを取得する。", fixedTarget, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task エイリアス経由で書いた属性でも消せる()
    {
        // 診断の位置は AttributeData.ApplicationSyntaxReference から作られるので、CodeFix は名前の照合をせずに
        // 実際に書かれた AttributeSyntax へ到達できる。
        var source = MarkerAttributeFramework.Source + """

            namespace App
            {
                using AC = PSAsync2.AsyncCmdletAttribute;

                [AC]
                public partial class C : System.Management.Automation.Cmdlet
                {
                    protected override void BeginProcessing() { }

                    protected override void ProcessRecord() { }

                    protected override void EndProcessing() { }
                }
            }
            """;

        var fixedTarget = MarkerAttributeFramework.TargetOf(
            await ApplyAsync(source, DiagnosticIds.NoValidAsyncPhaseDeclared).ConfigureAwait(false));

        Assert.DoesNotContain("[AC]", fixedTarget, StringComparison.Ordinal);
        // using エイリアスの宣言自体は残る (他の用途があるかは利用者しか知らない)。
        Assert.Contains("using AC = PSAsync2.AsyncCmdletAttribute;", fixedTarget, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task PSA1011のCmdlet派生でない型からも消せる()
    {
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public partial class C
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        var fixedTarget = MarkerAttributeFramework.TargetOf(
            await ApplyAsync(source, DiagnosticIds.MarkerAttributeOnNonCmdletType).ConfigureAwait(false));

        Assert.DoesNotContain("AsyncCmdlet", fixedTarget, StringComparison.Ordinal);
        Assert.Contains("public partial class C", fixedTarget, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task PSA1011のプロバイダーのマーカー属性も消せる()
    {
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdletProvider]
            public partial class P
            {
            }
            """;

        var fixedTarget = MarkerAttributeFramework.TargetOf(
            await ApplyAsync(source, DiagnosticIds.MarkerAttributeOnNonCmdletType).ConfigureAwait(false));

        Assert.DoesNotContain("AsyncCmdletProvider", fixedTarget, StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="source" /> の <paramref name="diagnosticId" /> に対する CodeFix を適用した結果を返す。
    /// </summary>
    private static Task<string> ApplyAsync(
        string source,
        string diagnosticId)
    {
        return CodeFixTestHost.ApplyCodeFixAsync(
            source,
            new AsyncCmdletAnalyzer(),
            new RemoveMarkerAttributeCodeFixProvider(),
            diagnosticId);
    }
}
