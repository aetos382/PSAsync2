using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes;

/// <summary>
/// PSA1012 (<c>[AsyncCmdlet]</c> 型のあるフェーズが非同期化されていない) に対して、
/// <c>{Phase}Async</c> メソッドの雛形を追加する CodeFix。
/// </summary>
/// <remarks>
/// <para>
/// PSA1012 は既定で <see cref="DiagnosticSeverity.Hidden"/> (= <c>.editorconfig</c> の <c>silent</c>) であり、
/// 利用者に波線もエラー一覧の項目も見せない。それでも Silent の規則に登録された CodeFix は IDE の電球に
/// 提示されるのが Roslyn の仕様なので、「診断は見せず、雛形の追加だけを候補として出す」が成立する
/// (<c>None</c> にすると提示されない)。
/// </para>
/// <para>
/// この診断はフェーズごとに独立して報告されるので、1 つの型に最大 3 件付く。どのフェーズの修正かは
/// <see cref="Diagnostic.Properties"/> の <c>AsyncMethodName</c> から取る (ローカライズで変わるメッセージ文字列を
/// 解析しない)。同じ理由で <see cref="CodeAction"/> のタイトルと <c>equivalenceKey</c> にもメソッド名を含める —
/// 3 件が同時に電球へ並ぶため区別が必要で、FixAll もフェーズ単位で束ねる必要がある。
/// </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddAsyncPhaseCodeFixProvider))]
[Shared]
public sealed class AddAsyncPhaseCodeFixProvider :
    CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.AsyncPhaseNotDeclared,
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
            if (!diagnostic.Properties.TryGetValue(AsyncCmdletAnalyzer.AsyncMethodNameProperty, out var asyncMethodName) ||
                asyncMethodName is null or "")
            {
                continue;
            }

            // 診断はクラス識別子に付いているので、その宣言を辿る。
            if (root.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<ClassDeclarationSyntax>() is not { } classDeclaration)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: CodeFixTitles.Format(nameof(Messages.CodeFixAddAsyncPhaseTitle), asyncMethodName),
                    createChangedDocument: ct => AddAsyncPhaseAsync(context.Document, classDeclaration, asyncMethodName, ct),
                    equivalenceKey: DiagnosticIds.AsyncPhaseNotDeclared + ":" + asyncMethodName),
                diagnostic);
        }
    }

    /// <summary>
    /// <paramref name="classDeclaration"/> に <paramref name="asyncMethodName"/> の雛形を追加する。
    /// </summary>
    private static async Task<Document> AddAsyncPhaseAsync(
        Document document,
        ClassDeclarationSyntax classDeclaration,
        string asyncMethodName,
        CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor
            .CreateAsync(document, cancellationToken)
            .ConfigureAwait(false);

        editor.AddMember(classDeclaration, CreateAsyncPhaseStub(asyncMethodName));

        return editor.GetChangedDocument();
    }

    /// <summary>
    /// <c>private async PSTask {asyncMethodName}(CancellationToken cancellationToken) { throw new NotImplementedException(); }</c>
    /// の宣言構文を生成する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>async</c> を付ける。</b> 非同期フェーズに書くのはまず <c>await</c> を含む本体なので、利用者が自分で
    /// 足す手間を省く。<c>async</c> の有無で投げた例外の扱いは変わらない — どちらも <c>RunAsyncMethod</c> の
    /// 呼び出し元 (= 生成された同期フェーズ) へ、同期フェーズで直接投げたのと同じようにラップされず伝播する
    /// (非 async は <c>PSTask</c> の生成前に抜け、async は <c>PSTaskState</c> が
    /// <c>ExceptionDispatchInfo</c> で捕捉して <c>GetResult</c> で再送出する)。
    /// </para>
    /// <para>
    /// 型名は <c>global::</c> で完全修飾して組み立て、<see cref="Simplifier.Annotation"/> を付ける。
    /// <see cref="CodeAction"/> が操作を作る際の後処理が Simplifier / Formatter を走らせるので、
    /// ファイルの <c>using</c> があれば短縮され、無ければ完全修飾のまま<b>正しく</b>残る。
    /// </para>
    /// </remarks>
    private static MethodDeclarationSyntax CreateAsyncPhaseStub(
        string asyncMethodName)
    {
        const string CancellationTokenParameterName = "cancellationToken";

        var returnType = SyntaxFactory
            .ParseTypeName("global::PSAsync2.PSTask")
            .WithAdditionalAnnotations(Simplifier.Annotation);

        var parameterType = SyntaxFactory
            .ParseTypeName("global::System.Threading.CancellationToken")
            .WithAdditionalAnnotations(Simplifier.Annotation);

        var exceptionType = SyntaxFactory
            .ParseTypeName("global::System.NotImplementedException")
            .WithAdditionalAnnotations(Simplifier.Annotation);

        return SyntaxFactory
            .MethodDeclaration(returnType, asyncMethodName)
            .WithModifiers(SyntaxFactory.TokenList(
                SyntaxFactory.Token(SyntaxKind.PrivateKeyword),
                SyntaxFactory.Token(SyntaxKind.AsyncKeyword)))
            .WithParameterList(SyntaxFactory.ParameterList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory
                    .Parameter(SyntaxFactory.Identifier(CancellationTokenParameterName))
                    .WithType(parameterType))))
            .WithBody(SyntaxFactory.Block(SyntaxFactory.ThrowStatement(
                SyntaxFactory.ObjectCreationExpression(
                    exceptionType,
                    SyntaxFactory.ArgumentList(),
                    initializer: null))))
            .WithAdditionalAnnotations(Formatter.Annotation);
    }
}
