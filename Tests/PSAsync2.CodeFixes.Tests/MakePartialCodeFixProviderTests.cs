using System;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes.Tests;

/// <summary>
/// <see cref="MakePartialCodeFixProvider" /> が PSA1007 に対して <c>partial</c> 修飾子を追加することを検証する。
/// </summary>
[TestClass]
public sealed class MakePartialCodeFixProviderTests
{
    [TestMethod]
    public async Task 非partialなクラスにpartialを付ける()
    {
        var source = MarkerAttributeFramework.Source + """

            [PSAsync2.AsyncCmdlet]
            public class C : System.Management.Automation.Cmdlet
            {
                PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
            }
            """;

        var fixedSource = await ApplyAsync(source).ConfigureAwait(false);

        Assert.Contains("public partial class C : System.Management.Automation.Cmdlet", fixedSource, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 修飾子が無い入れ子の外側にpartialを付けてもインデントが崩れない()
    {
        // 修飾子リストが空の class に partial を差すと、class キーワードが持つ leading trivia (インデント) の
        // 移動が要る。SyntaxGenerator.WithModifiers に委ねているので Roslyn が面倒を見る。
        var source = MarkerAttributeFramework.Source + """

            public class Outer
            {
                class Middle
                {
                    [PSAsync2.AsyncCmdlet]
                    partial class C : System.Management.Automation.Cmdlet
                    {
                        PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                    }
                }
            }
            """;

        var fixedSource = await ApplyAsync(source).ConfigureAwait(false);

        Assert.Contains("    partial class Middle\n    {", fixedSource, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 入れ子で外側と内側の両方が非partialなら内側の診断は内側だけを直す()
    {
        // 1 件 1 宣言方式の固定。1 件の修正で祖先まで書き換える作りにすると、2 件の診断が同じ Outer を
        // 書き換えることになり FixAll (BatchFixer) で編集が衝突する。
        var source = MarkerAttributeFramework.Source + """

            public class Outer
            {
                [PSAsync2.AsyncCmdlet]
                class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var fixedSource = await ApplyAsync(source, "C").ConfigureAwait(false);

        Assert.Contains("partial class C : System.Management.Automation.Cmdlet", fixedSource, StringComparison.Ordinal);
        Assert.Contains("public class Outer", fixedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("public partial class Outer", fixedSource, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 入れ子で外側の診断を選べば外側だけを直す()
    {
        var source = MarkerAttributeFramework.Source + """

            public class Outer
            {
                [PSAsync2.AsyncCmdlet]
                class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var fixedSource = await ApplyAsync(source, "Outer").ConfigureAwait(false);

        Assert.Contains("public partial class Outer", fixedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("partial class C", fixedSource, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 外側がrecordでもpartialを付ける()
    {
        // 入れ子の外側は class とは限らない。partial 宣言で型の種類が食い違うと CS0261 になるため、
        // 修飾子の追加だけを行って宣言の種類には触れない。
        var source = MarkerAttributeFramework.Source + """

            public record Outer
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var fixedSource = await ApplyAsync(source).ConfigureAwait(false);

        Assert.Contains("public partial record Outer", fixedSource, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task 外側がstructでもpartialを付ける()
    {
        var source = MarkerAttributeFramework.Source + """

            public struct Outer
            {
                [PSAsync2.AsyncCmdlet]
                partial class C : System.Management.Automation.Cmdlet
                {
                    PSAsync2.PSTask ProcessRecordAsync(System.Threading.CancellationToken ct) => default;
                }
            }
            """;

        var fixedSource = await ApplyAsync(source).ConfigureAwait(false);

        Assert.Contains("public partial struct Outer", fixedSource, StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="source" /> の PSA1007 のうち最初の 1 件に対して CodeFix を適用した結果を返す。
    /// </summary>
    private static Task<string> ApplyAsync(
        string source)
    {
        return CodeFixTestHost.ApplyCodeFixAsync(
            source,
            new AsyncCmdletAnalyzer(),
            new MakePartialCodeFixProvider(),
            DiagnosticIds.MissingPartialModifier);
    }

    /// <summary>
    /// <paramref name="source" /> の PSA1007 のうち、<paramref name="typeName" /> の型を指すものに対して
    /// CodeFix を適用した結果を返す。
    /// </summary>
    /// <remarks>
    /// 入れ子で外側と内側の両方が非 <c>partial</c> なら PSA1007 は 2 件出るため、ID では目的の 1 件を選べない。
    /// 診断のメッセージ引数は文言のローカライズに左右されるので、位置が指すソーステキスト (型の識別子) で選ぶ。
    /// </remarks>
    private static Task<string> ApplyAsync(
        string source,
        string typeName)
    {
        return CodeFixTestHost.ApplyCodeFixAsync(
            source,
            new AsyncCmdletAnalyzer(),
            new MakePartialCodeFixProvider(),
            d => d.Id == DiagnosticIds.MissingPartialModifier && GetLocationText(d) == typeName,
            $"{DiagnosticIds.MissingPartialModifier} ({typeName})");
    }

    /// <summary>
    /// <paramref name="diagnostic" /> の位置が指すソーステキストを返す。
    /// </summary>
    private static string GetLocationText(
        Diagnostic diagnostic)
    {
        var location = diagnostic.Location;

        return location.SourceTree is null
            ? string.Empty
            : location.SourceTree.GetText().ToString(location.SourceSpan);
    }
}
