using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes;

/// <summary>
/// 何も生成していないマーカー属性を削除する CodeFix。
/// </summary>
/// <remarks>
/// <para>
/// 対応する診断 (設計文書 §9.4):
/// </para>
/// <list type="bullet">
/// <item><b>PSA1010</b>: <c>[AsyncCmdlet]</c> が付いているのに、認識される <c>{Phase}Async</c> の宣言が 1 つも無い。</item>
/// <item><b>PSA1011</b>: マーカー属性が対応する基底型 (<c>Cmdlet</c> / <c>CmdletProvider</c>) を継承していない型に付いている。</item>
/// </list>
/// <para>
/// どちらも「この属性は何もしていない」以外に読み方が無いので、外しても実行時の挙動は変わらない。適用すれば
/// ビルドは通り、意味論も変わらず、診断も消えるので、CodeFix のマナー (完結する修正だけを出す) を満たす。
/// もう一つの直し方 (非同期フェーズを足す / 基底クラスを継承する) は利用者しか意図を知らないので、
/// 診断のメッセージと説明で案内するに留める。
/// </para>
/// <para>
/// PSA1008 (ジェネリック型) には「属性を外す」を出さない。機械的に消して差し支えないのは PSA1010 / PSA1011 と
/// 同じだが、PSA1008 で属性を外す案を先に見せると「ジェネリックのまま非同期化を諦める」方向へ誤誘導するため。
/// </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RemoveMarkerAttributeCodeFixProvider))]
[Shared]
public sealed class RemoveMarkerAttributeCodeFixProvider :
    CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.NoValidAsyncPhaseDeclared,
        DiagnosticIds.MarkerAttributeOnNonCmdletType,
    ];

    /// <inheritdoc />
    public override FixAllProvider? GetFixAllProvider()
    {
        return WellKnownFixAllProviders.BatchFixer;
    }

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(
        CodeFixContext context)
    {
        var root = await context.Document
            .GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);

        if (root is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            // 診断の位置は属性そのものなので、その AttributeSyntax を辿る
            // (Analyzer は AttributeData.ApplicationSyntaxReference から位置を作っているため、
            // using エイリアス経由で書かれていても名前の照合なしに正しい属性へ到達できる)。
            if (root.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<AttributeSyntax>() is not { } attribute)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: CodeFixTitles.Format(nameof(Messages.CodeFixRemoveMarkerAttributeTitle), attribute.Name.ToString()),
                    createChangedDocument: ct => RemoveAttributeAsync(context.Document, attribute, ct),
                    equivalenceKey: DiagnosticIds.NoValidAsyncPhaseDeclared),
                diagnostic);
        }
    }

    /// <summary>
    /// <paramref name="attribute"/> を削除する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>[Cmdlet("Get", "Foo"), AsyncCmdlet]</c> のように同じ角括弧に複数の属性が並んでいる場合は
    /// <see cref="AttributeSyntax"/> だけを消せばよいが、その角括弧に属性が 1 つしか無い場合は空の <c>[]</c> が
    /// 残って構文エラーになる。よって属性リストごと消すか属性だけ消すかを、リスト内の属性の数で分岐する。
    /// </para>
    /// <para>
    /// 属性リストごと消す場合は<b>そのリストの先頭トリビアを消さずに残す。</b> 属性が宣言の先頭にあるとき、
    /// 直前の doc コメントや <c>#region</c>・通常のコメントはその属性リストの先頭トリビアとして付いているため、
    /// 既定の削除 (先頭トリビアも落とす) をそのまま使うと利用者の書いたコメントが黙って消える。
    /// リストの先頭トリビアは末尾にその行のインデントを含んでおり、除去後に先頭となるトークンのインデントと
    /// 同じ役割を果たすので、宣言の先頭トリビアとしてそのまま付け替えればインデントも保たれる。
    /// </para>
    /// </remarks>
    private static async Task<Document> RemoveAttributeAsync(
        Document document,
        AttributeSyntax attribute,
        CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor
            .CreateAsync(document, cancellationToken)
            .ConfigureAwait(false);

        if (attribute.Parent is AttributeListSyntax { Attributes.Count: 1 } attributeList &&
            attributeList.Parent is { } declaration)
        {
            var newDeclaration = declaration
                .RemoveNode(attributeList, SyntaxRemoveOptions.KeepUnbalancedDirectives)!
                .WithLeadingTrivia(declaration.GetLeadingTrivia());

            editor.ReplaceNode(declaration, newDeclaration);
        }
        else
        {
            editor.RemoveNode(attribute);
        }

        return editor.GetChangedDocument();
    }
}
