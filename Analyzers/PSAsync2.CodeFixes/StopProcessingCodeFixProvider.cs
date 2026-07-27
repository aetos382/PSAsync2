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

using PSAsync2.Analyzers;

namespace PSAsync2.CodeFixes;

/// <summary>
/// 層 3 (古い環境で基底クラスを継承しない利用者) 向けに、<c>StopProcessing</c> から
/// <c>StopAsyncMethods(this)</c> を呼ぶ <c>StopProcessing</c> のオーバーライドを自動生成する CodeFix。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AsyncCmdletAnalyzer"/> の停止処理の欠落診断 (設計文書 §9.4) に対応する:
/// </para>
/// <list type="bullet">
/// <item><b>PSA1001</b> (Cmdlet が <c>StopProcessing</c> 未オーバーライド) / <b>PSA1003</b>
/// (Provider が <c>StopProcessing</c> 未オーバーライド): <c>this.StopAsyncMethods()</c> を呼ぶ
/// <c>StopProcessing</c> オーバーライドを新規に追加する。</item>
/// <item><b>PSA1002</b> (<c>StopProcessing</c> はあるが <c>StopAsyncMethods</c> を呼んでいない):
/// 既存の <c>StopProcessing</c> 本体の先頭に <c>this.StopAsyncMethods()</c> の呼び出しを差し込む。</item>
/// </list>
/// <para>
/// PSA1004 (冗長な <c>ConfigureAwait</c>) / PSA1005 (無意味な基底継承) は対象外。前者は削除で足りるが
/// 停止処理とは無関係の別修正であり、後者は雛形の意図が一意に定まらないため CodeFix を提供しない。
/// </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(StopProcessingCodeFixProvider))]
[Shared]
public sealed class StopProcessingCodeFixProvider :
    CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DiagnosticIds.StopProcessingNotWired,
        DiagnosticIds.StopAsyncMethodsNotCalled,
        DiagnosticIds.ProviderStopProcessingRequired,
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
            var node = root.FindNode(diagnostic.Location.SourceSpan);

            if (diagnostic.Id == DiagnosticIds.StopAsyncMethodsNotCalled)
            {
                // PSA1002: 診断は StopProcessing の識別子に付いているので、その宣言を辿る。
                if (node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } stopProcessing)
                {
                    continue;
                }

                context.RegisterCodeFix(
                    CodeAction.Create(
                        title: Messages.CodeFixCallStopAsyncMethodsTitle,
                        createChangedDocument: ct => AddStopAsyncMethodsCallAsync(context.Document, stopProcessing, ct),
                        equivalenceKey: DiagnosticIds.StopAsyncMethodsNotCalled),
                    diagnostic);

                continue;
            }

            // PSA1001 / PSA1003: 診断はクラス識別子に付いているので、その宣言を辿る。
            if (node.FirstAncestorOrSelf<ClassDeclarationSyntax>() is not { } classDeclaration)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: Messages.CodeFixWireStopProcessingTitle,
                    createChangedDocument: ct => AddStopProcessingOverrideAsync(context.Document, classDeclaration, ct),
                    equivalenceKey: DiagnosticIds.StopProcessingNotWired),
                diagnostic);
        }
    }

    /// <summary>
    /// <paramref name="classDeclaration"/> に <c>protected override void StopProcessing() =&gt; this.StopAsyncMethods();</c>
    /// のオーバーライドを追加する。
    /// </summary>
    private static async Task<Document> AddStopProcessingOverrideAsync(
        Document document,
        ClassDeclarationSyntax classDeclaration,
        CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor
            .CreateAsync(document, cancellationToken)
            .ConfigureAwait(false);

        var stopProcessing = CreateStopProcessingOverride();

        editor.AddMember(classDeclaration, stopProcessing);

        return editor.GetChangedDocument();
    }

    /// <summary>
    /// <paramref name="stopProcessing"/> の本体の先頭に <c>this.StopAsyncMethods();</c> の呼び出しを差し込む。
    /// </summary>
    private static async Task<Document> AddStopAsyncMethodsCallAsync(
        Document document,
        MethodDeclarationSyntax stopProcessing,
        CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor
            .CreateAsync(document, cancellationToken)
            .ConfigureAwait(false);

        var call = SyntaxFactory.ExpressionStatement(CreateStopAsyncMethodsInvocation());

        if (stopProcessing.Body is { } body)
        {
            var newBody = body.WithStatements(body.Statements.Insert(0, call));

            editor.ReplaceNode(body, newBody);
        }
        else if (stopProcessing.ExpressionBody is { } expressionBody)
        {
            // 式本体 (=> ...) の StopProcessing は、既存の式と新しい呼び出しを持つブロック本体へ書き換える。
            var newBody = SyntaxFactory.Block(
                call,
                SyntaxFactory.ExpressionStatement(expressionBody.Expression));

            var newMethod = stopProcessing
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(newBody);

            editor.ReplaceNode(stopProcessing, newMethod);
        }
        else
        {
            // 本体が無い (部分メソッド等の) 想定外ケースでは何もしない。
            return document;
        }

        return editor.GetChangedDocument();
    }

    /// <summary>
    /// <c>protected override void StopProcessing() =&gt; this.StopAsyncMethods();</c> の宣言構文を生成する。
    /// </summary>
    private static MethodDeclarationSyntax CreateStopProcessingOverride()
    {
        return SyntaxFactory
            .MethodDeclaration(
                SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.VoidKeyword)),
                WellKnownTypeNames.StopProcessing)
            .WithModifiers(SyntaxFactory.TokenList(
                SyntaxFactory.Token(SyntaxKind.ProtectedKeyword),
                SyntaxFactory.Token(SyntaxKind.OverrideKeyword)))
            .WithExpressionBody(SyntaxFactory.ArrowExpressionClause(CreateStopAsyncMethodsInvocation()))
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken))
            .WithAdditionalAnnotations(Formatter.Annotation);
    }

    /// <summary>
    /// <c>this.StopAsyncMethods()</c> の呼び出し式を生成する。
    /// </summary>
    private static InvocationExpressionSyntax CreateStopAsyncMethodsInvocation()
    {
        return SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                SyntaxFactory.ThisExpression(),
                SyntaxFactory.IdentifierName(WellKnownTypeNames.StopAsyncMethods)));
    }
}
