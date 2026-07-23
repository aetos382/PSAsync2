using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PSAsync2.Analyzers;

/// <summary>
/// PSAsync2 の設計思想と正面衝突する 2 つの Code Analysis ルールを、<c>PSTask</c> 文脈に限って抑制する
/// <see cref="DiagnosticSuppressor"/>。
/// </summary>
/// <remarks>
/// <para>
/// 抑制する診断は 2 つ (設計文書 §9.3)。いずれも属性の有無に依存せず、構文とシンボルから <c>PSTask</c> 文脈と
/// 判定できたものにだけ <see cref="SuppressionDescriptor"/> を返す。静的 <c>RunAsyncMethod</c> 直呼びの利用者も
/// 恩恵を受ける。
/// </para>
/// <list type="bullet">
/// <item>
/// <b>CA2007</b> (<c>ConfigureAwait</c> を付けろ): PSAsync2 は継続をメインスレッドへ戻すのを awaiter の
/// コンテキストキャプチャではなくビルダー側 (<c>PSTaskMethodBuilder</c>) で行う。ビルダーは await した式の
/// awaiter 型を問わず継続をポンプへ Post するため、<c>await Task.Delay(...)</c> のような標準 <c>Task</c> の await に
/// <c>ConfigureAwait(false)</c> を付けても継続は必ずメインスレッドへ戻り、意味を持たない。よって
/// <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返す async 関数 (メソッド・ラムダ・ローカル関数) 内の<b>すべての</b> await に対して
/// 抑制する。判定は await 式の型ではなく、それを囲む関数の戻り値型で行う (<c>PSTask</c> 自体は <c>ConfigureAwait</c> を
/// 持たず、そもそも CA2007 の対象にならない)。
/// </item>
/// <item>
/// <b>CA1849</b> (async 内で同期 API を呼ぶな): <c>WriteObject</c> などの同期 <c>Cmdlet</c>
/// API はメインスレッドで呼ぶのが<b>正しい</b> (元スレッド保証)。<c>Cmdlet</c> の
/// 同期メンバ呼び出しに対して抑制する。
/// </item>
/// </list>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AsyncMethodDiagnosticSuppressor :
    DiagnosticSuppressor
{
    /// <summary>抑制対象の <c>CA2007</c> の診断 ID。</summary>
    private const string ConfigureAwaitRuleId = "CA2007";

    /// <summary>抑制対象の <c>CA1849</c> の診断 ID。</summary>
    private const string SyncApiRuleId = "CA1849";

    private static readonly SuppressionDescriptor ConfigureAwaitSuppression = new(
        id: DiagnosticIds.SuppressConfigureAwait,
        suppressedDiagnosticId: ConfigureAwaitRuleId,
        justification: CreateJustification(nameof(Messages.SuppressConfigureAwaitJustification)));

    private static readonly SuppressionDescriptor SyncOutputSuppression = new(
        id: DiagnosticIds.SuppressSyncOutput,
        suppressedDiagnosticId: SyncApiRuleId,
        justification: CreateJustification(nameof(Messages.SuppressSyncOutputJustification)));

    /// <inheritdoc />
    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } = [ConfigureAwaitSuppression, SyncOutputSuppression];

    /// <summary>
    /// <paramref name="resourceName"/> のリソースを引く <see cref="LocalizableResourceString"/> を生成する。
    /// 文言は <c>Messages.resx</c> (英語) / <c>Messages.ja.resx</c> (日本語) で管理する。
    /// </summary>
    private static LocalizableResourceString CreateJustification(
        string resourceName)
    {
        return new LocalizableResourceString(resourceName, Messages.ResourceManager, typeof(Messages));
    }

    /// <inheritdoc />
    public override void ReportSuppressions(
        SuppressionAnalysisContext context)
    {
        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            switch (diagnostic.Id)
            {
                case ConfigureAwaitRuleId:
                    TrySuppressConfigureAwait(context, diagnostic);
                    break;

                case SyncApiRuleId:
                    TrySuppressSyncApi(context, diagnostic);
                    break;

                default:
                    break;
            }
        }
    }

    /// <summary>
    /// CA2007 の報告位置を囲む async 関数の戻り値型が <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> なら抑制する。
    /// </summary>
    /// <remarks>
    /// 判定軸は await 式の型ではなく、それを囲む関数 (メソッド・ラムダ・ローカル関数) の戻り値型。
    /// <c>PSTaskMethodBuilder</c> は await した式の awaiter 型を問わず継続をポンプへ戻すため、
    /// <c>PSTask</c> を返す関数内なら標準 <c>Task</c> の await でも <c>ConfigureAwait</c> は無意味になる。
    /// </remarks>
    private static void TrySuppressConfigureAwait(
        SuppressionAnalysisContext context,
        Diagnostic diagnostic)
    {
        var node = GetNodeForDiagnostic(diagnostic);
        if (node is null)
        {
            return;
        }

        var awaitExpression = node.FirstAncestorOrSelf<AwaitExpressionSyntax>();
        if (awaitExpression is null)
        {
            return;
        }

        var semanticModel = context.GetSemanticModel(awaitExpression.SyntaxTree);

        if (!AsyncFunctionContext.IsInPSTaskReturningFunction(awaitExpression, semanticModel, context.Compilation, context.CancellationToken))
        {
            return;
        }

        context.ReportSuppression(Suppression.Create(ConfigureAwaitSuppression, diagnostic));
    }

    /// <summary>
    /// CA1849 の報告位置にある呼び出しが <c>Cmdlet</c> の
    /// 同期メンバなら抑制する。
    /// </summary>
    private static void TrySuppressSyncApi(
        SuppressionAnalysisContext context,
        Diagnostic diagnostic)
    {
        var node = GetNodeForDiagnostic(diagnostic);
        if (node is null)
        {
            return;
        }

        var invocation = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (invocation is null)
        {
            return;
        }

        var semanticModel = context.GetSemanticModel(invocation.SyntaxTree);
        var symbol = semanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol;

        if (symbol is not IMethodSymbol method)
        {
            return;
        }

        if (!IsDeclaredOnCmdlet(method.ContainingType, context.Compilation))
        {
            return;
        }

        context.ReportSuppression(Suppression.Create(SyncOutputSuppression, diagnostic));
    }

    /// <summary>
    /// <paramref name="containingType"/> が <c>Cmdlet</c> そのものかどうかを
    /// 判定する。同期出力メンバ (<c>WriteObject</c> / <c>ShouldProcess</c> 等) はいずれも <c>Cmdlet</c> に宣言されている。
    /// 派生型に利用者が独自定義した同期メソッドまで巻き込まないよう、宣言型は <c>Cmdlet</c> 完全一致に限定する。
    /// </summary>
    private static bool IsDeclaredOnCmdlet(
        INamedTypeSymbol? containingType,
        Compilation compilation)
    {
        return CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.Cmdlet, containingType);
    }

    /// <summary>
    /// 診断の報告位置に対応する構文ノードを取得する。取得できなければ <c>null</c>。
    /// </summary>
    private static SyntaxNode? GetNodeForDiagnostic(
        Diagnostic diagnostic)
    {
        var tree = diagnostic.Location.SourceTree;
        if (tree is null)
        {
            return null;
        }

        var root = tree.GetRoot();

        return root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
    }
}
