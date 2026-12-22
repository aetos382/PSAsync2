using System;
using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

// ここに定義するのは本物の CA アナライザーの代役 (テスト専用スタブ) であり、配布される Roslyn コンポーネントではない。
// そのため実運用アナライザー向けの各種ルールは意図的に外す:
//   RS1036 … テスト プロジェクトが Analyzer を含むが EnforceExtendedAnalyzerRules が設定されていない
//   RS1041 … net11.0 のテストアセンブリに置くことを許容
//   RS1029 … 本物と同じ ID (CA2007 / CA1849) を名乗るのが代役の目的
//   RS2008 … リリース追跡は不要
#pragma warning disable RS1036, RS1041, RS1029, RS2008

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// 本物の <c>CA2007</c> アナライザー (<c>Microsoft.CodeAnalysis.NetAnalyzers</c>) の代役として、
/// <c>await</c> 式のオペランドに <c>CA2007</c> と同じ ID・位置で診断を報告するテスト用アナライザー。
/// </summary>
/// <remarks>
/// <see cref="AsyncMethodDiagnosticSuppressor"/> は報告済み診断の ID と位置しか見ないため、代役でも本物と同じ入力を
/// Suppressor に与えられる。NetAnalyzers への依存を避け、テストを決定論的にするための土台
/// (設計文書 §9.5 の「Verifier を使わない手動駆動」に沿う)。
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StubConfigureAwaitAnalyzer :
    DiagnosticAnalyzer
{
    /// <summary>本物の <c>CA2007</c> と同じ ID を名乗る記述子。</summary>
    public static readonly DiagnosticDescriptor Rule = new(
        id: "CA2007",
        title: "Consider calling ConfigureAwait on the awaited task",
        messageFormat: "Consider calling ConfigureAwait on the awaited task",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeAwait, SyntaxKind.AwaitExpression);
    }

    private static void AnalyzeAwait(
        SyntaxNodeAnalysisContext context)
    {
        var awaitExpression = (AwaitExpressionSyntax)context.Node;

        // 本物の CA2007 は await されるタスク式そのものの位置に報告する。
        var location = awaitExpression.Expression.GetLocation();

        context.ReportDiagnostic(Diagnostic.Create(Rule, location));
    }
}

/// <summary>
/// 本物の <c>CA1849</c> アナライザーの代役として、メソッド呼び出しに <c>CA1849</c> と同じ ID・位置で
/// 診断を報告するテスト用アナライザー。
/// </summary>
/// <remarks>詳細は <see cref="StubConfigureAwaitAnalyzer"/> と同じ。</remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StubSyncApiAnalyzer :
    DiagnosticAnalyzer
{
    /// <summary>本物の <c>CA1849</c> と同じ ID を名乗る記述子。</summary>
    public static readonly DiagnosticDescriptor Rule = new(
        id: "CA1849",
        title: "Call async methods when in an async method",
        messageFormat: "Call async methods when in an async method",
        category: "Performance",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    }

    private static void AnalyzeInvocation(
        SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.GetLocation()));
    }
}
