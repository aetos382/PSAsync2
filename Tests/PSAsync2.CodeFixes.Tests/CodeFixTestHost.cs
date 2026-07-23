using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace PSAsync2.CodeFixes.Tests;

/// <summary>
/// CodeFix を <c>Microsoft.CodeAnalysis.*.Testing</c> の Verifier を使わず手動で駆動するためのヘルパー。
/// </summary>
/// <remarks>
/// 着手順・方針は設計文書 §9.5 を参照。Analyzer / Suppressor 専用の
/// <c>PSAsync2.Analyzers.Tests</c> は Workspaces に依存させないため、CodeFix (Workspaces 必須) の駆動は
/// このプロジェクトへ分離している。参照集合は <c>Basic.Reference.Assemblies.Net100</c> で供給する。
/// </remarks>
internal static class CodeFixTestHost
{
    /// <summary>
    /// <paramref name="analyzer"/> が報告した診断のうち <paramref name="expectedDiagnosticId"/> の最初の 1 件に対して
    /// <paramref name="codeFixProvider"/> の CodeFix を適用し、修正後のソーステキストを返す。
    /// </summary>
    /// <remarks>
    /// <see cref="AdhocWorkspace"/> 上に単一ドキュメントのプロジェクトを組み立てて、Analyzer 実行 → CodeFix 登録 →
    /// 先頭アクション適用の一連を手動で駆動する。PowerShell の参照は含めず、層 1 の機能検出
    /// (<c>Cmdlet.PipelineStopToken</c> の有無) はテストソースへ埋め込む型定義で切り替える。
    /// </remarks>
    public static async Task<string> ApplyCodeFixAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider codeFixProvider,
        string expectedDiagnosticId,
        CancellationToken cancellationToken = default)
    {
        using var workspace = new AdhocWorkspace();

        var references = Basic.Reference.Assemblies.Net100.References.All.Cast<MetadataReference>();

        var project = workspace
            .AddProject("Tests", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithMetadataReferences(references);

        var document = project.AddDocument("Source.cs", SourceText.From(source));

        var compilation = await document.Project
            .GetCompilationAsync(cancellationToken)
            .ConfigureAwait(false);

        var compileErrors = compilation!.GetDiagnostics(cancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToImmutableArray();

        Assert.IsTrue(
            compileErrors.IsEmpty,
            "埋め込みソースにコンパイルエラーがある: " + string.Join("; ", compileErrors.Select(static d => d.ToString())));

        var diagnostics = await RunAnalyzerAsync(analyzer, compilation, cancellationToken)
            .ConfigureAwait(false);

        var diagnostic = diagnostics.First(d => d.Id == expectedDiagnosticId);

        var actions = new List<CodeAction>();

        var codeFixContext = new CodeFixContext(
            document,
            diagnostic,
            (action, _) => actions.Add(action),
            cancellationToken);

        await codeFixProvider
            .RegisterCodeFixesAsync(codeFixContext)
            .ConfigureAwait(false);

        if (actions.Count == 0)
        {
            throw new InvalidOperationException($"CodeFix は {expectedDiagnosticId} に対するアクションを登録しなかった。");
        }

        var operations = await actions[0]
            .GetOperationsAsync(cancellationToken)
            .ConfigureAwait(false);

        var applyChanges = operations
            .OfType<ApplyChangesOperation>()
            .First();

        var changedDocument = applyChanges.ChangedSolution.GetDocument(document.Id)!;

        var text = await changedDocument
            .GetTextAsync(cancellationToken)
            .ConfigureAwait(false);

        return text.ToString();
    }

    /// <summary>
    /// アナライザーを走らせ、報告された診断を返す。
    /// </summary>
    private static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
        DiagnosticAnalyzer analyzer,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        var withAnalyzers = compilation.WithAnalyzers([analyzer]);

        return await withAnalyzers
            .GetAnalyzerDiagnosticsAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
