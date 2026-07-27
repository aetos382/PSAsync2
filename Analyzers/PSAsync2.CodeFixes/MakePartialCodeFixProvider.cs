using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes;

/// <summary>
/// PSA1007 (マーカー属性付きの型、またはそれを包む外側の型が <c>partial</c> でない) に対して、
/// その型宣言に <c>partial</c> 修飾子を付ける CodeFix。
/// </summary>
/// <remarks>
/// <para>
/// <b>1 件の診断で 1 つの宣言だけを直す。入れ子の上位まで一括では直さない。</b> PSA1007 は <c>partial</c> を欠く段
/// ごとに 1 件報告されるため (<see cref="AsyncCmdletAnalyzer"/>)、1 件の修正が祖先まで書き換える作りにすると、
/// 2 件の診断が同じ外側の型を書き換えることになり FixAll (<see cref="WellKnownFixAllProviders.BatchFixer"/>) で
/// 編集が衝突する。1 件 1 宣言なら編集が交わらず、外側の分は自分の診断として残るので取りこぼしも起きない
/// (電球を 2 回押す、あるいは FixAll 一回で両方直る)。
/// </para>
/// <para>
/// この修正が単一ファイル内で完結し安全であることの根拠:
/// </para>
/// <list type="bullet">
/// <item><c>partial</c> でない型の宣言は必ず 1 つ (2 つあれば CS0101) なので、修正対象が一意に定まる。</item>
/// <item><c>partial</c> でない外側の型も宣言が 1 つで、かつ対象宣言の祖先として同じファイルにある。
/// よって別ファイルへの編集が発生しない。</item>
/// <item>修飾子リストが空の <c>class Outer</c> に <c>partial</c> を差すと、<c>class</c> キーワードが持つ
/// leading trivia (インデント) の移動が必要になる。これを自分で扱わずに
/// <see cref="SyntaxGenerator.WithModifiers(SyntaxNode, DeclarationModifiers)"/> へ委ねることで、trivia の扱いを
/// Roslyn に任せ、<c>record</c> / <c>struct</c> の入れ子外側も一様に正しく扱える。</item>
/// </list>
/// <para>
/// なお「外側の型も <c>partial</c>」は C# 一般の規則ではない (<c>class Outer { partial class Inner { } }</c> は
/// 合法)。制約が生じるのは PSAsync2 の <see cref="AsyncCmdletGenerator"/> が <c>Inner</c> を別ファイルで開き直す
/// 際に外側も <c>partial class Outer</c> として書き出すからで、PSAsync2 固有の要件である。
/// </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MakePartialCodeFixProvider))]
[Shared]
public sealed class MakePartialCodeFixProvider :
    CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.MissingPartialModifier,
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
            // 診断は partial を欠く型の識別子に付いているので、その宣言を辿る。
            if (root.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } declaration)
            {
                continue;
            }

            var typeName = declaration.Identifier.ValueText;

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: CodeFixTitles.Format(nameof(Messages.CodeFixMakePartialTitle), typeName),
                    createChangedDocument: ct => MakePartialAsync(context.Document, declaration, ct),
                    equivalenceKey: DiagnosticIds.MissingPartialModifier),
                diagnostic);
        }
    }

    /// <summary>
    /// <paramref name="declaration"/> に <c>partial</c> 修飾子を追加する。
    /// </summary>
    private static async Task<Document> MakePartialAsync(
        Document document,
        TypeDeclarationSyntax declaration,
        CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor
            .CreateAsync(document, cancellationToken)
            .ConfigureAwait(false);

        var generator = editor.Generator;

        var modifiers = generator.GetModifiers(declaration) | DeclarationModifiers.Partial;

        editor.ReplaceNode(
            declaration,
            (node, syntaxGenerator) => syntaxGenerator
                .WithModifiers(node, modifiers)
                .WithAdditionalAnnotations(Formatter.Annotation));

        return editor.GetChangedDocument();
    }
}
