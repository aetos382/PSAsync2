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
using Microsoft.VisualStudio.TestTools.UnitTesting;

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
    public static Task<string> ApplyCodeFixAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider codeFixProvider,
        string expectedDiagnosticId,
        CancellationToken cancellationToken = default)
    {
        return ApplyCodeFixAsync(
            source,
            analyzer,
            codeFixProvider,
            d => d.Id == expectedDiagnosticId,
            expectedDiagnosticId,
            cancellationToken);
    }

    /// <summary>
    /// <paramref name="analyzer"/> が報告した診断のうち <paramref name="diagnosticSelector"/> が真を返す最初の 1 件に
    /// 対して <paramref name="codeFixProvider"/> の CodeFix を適用し、修正後のソーステキストを返す。
    /// </summary>
    /// <remarks>
    /// 同一 ID の診断が複数出る場合 (入れ子で外側と内側の両方が非 <c>partial</c> な PSA1007、フェーズごとに
    /// 最大 3 件付く PSA1012) は、ID だけでは目的の 1 件を選べないためこちらを使う。
    /// <paramref name="description"/> はアクションが登録されなかったときの例外メッセージに使う。
    /// </remarks>
    public static async Task<string> ApplyCodeFixAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider codeFixProvider,
        Func<Diagnostic, bool> diagnosticSelector,
        string description,
        CancellationToken cancellationToken = default)
    {
        using var workspace = new AdhocWorkspace();

        var document = CreateDocument(workspace, source);

        var diagnostics = await RunAnalyzerAsync(document, analyzer, cancellationToken)
            .ConfigureAwait(false);

        var diagnostic = diagnostics.FirstOrDefault(diagnosticSelector)
            ?? throw new InvalidOperationException(
                $"{description} に対応する診断が報告されなかった。報告されたのは: " +
                (diagnostics.IsEmpty ? "(なし)" : string.Join("; ", diagnostics.Select(static d => d.ToString()))));

        var actions = await RegisterCodeFixesAsync(document, codeFixProvider, diagnostic, cancellationToken)
            .ConfigureAwait(false);

        if (actions.IsEmpty)
        {
            throw new InvalidOperationException($"CodeFix は {description} に対するアクションを登録しなかった。");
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

        // 改行は LF に揃える。このリポジトリのソースは LF (.gitattributes の eol=lf) なので生文字列リテラルで書く
        // 期待値も LF になるが、Roslyn が挿入する構文の既定の改行は CRLF で、修正後のテキストは両者が混ざる。
        // 検証したいのはインデントや行の並びであって改行の種類ではないため、ここで正規化する。
        return text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="diagnosticId"/> の診断すべてについて、<paramref name="codeFixProvider"/> が登録したアクションの
    /// タイトルを報告順に返す。
    /// </summary>
    /// <remarks>
    /// 1 つの型に複数件付く診断 (PSA1012) で「フェーズごとに別のアクションが登録され、タイトルで区別できる」ことを
    /// 検証するために使う。適用は行わない。
    /// </remarks>
    public static async Task<ImmutableArray<string>> GetCodeFixTitlesAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        CodeFixProvider codeFixProvider,
        string diagnosticId,
        CancellationToken cancellationToken = default)
    {
        using var workspace = new AdhocWorkspace();

        var document = CreateDocument(workspace, source);

        var diagnostics = await RunAnalyzerAsync(document, analyzer, cancellationToken)
            .ConfigureAwait(false);

        var titles = ImmutableArray.CreateBuilder<string>();

        foreach (var diagnostic in diagnostics.Where(d => d.Id == diagnosticId))
        {
            var actions = await RegisterCodeFixesAsync(document, codeFixProvider, diagnostic, cancellationToken)
                .ConfigureAwait(false);

            titles.AddRange(actions.Select(static action => action.Title));
        }

        return titles.ToImmutable();
    }

    /// <summary>
    /// <paramref name="workspace"/> に単一ドキュメントのプロジェクトを追加する。
    /// </summary>
    private static Document CreateDocument(
        AdhocWorkspace workspace,
        string source)
    {
        var references = Basic.Reference.Assemblies.Net100.References.All.Cast<MetadataReference>();

        var project = workspace
            .AddProject("Tests", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithMetadataReferences(references);

        return project.AddDocument("Source.cs", SourceText.From(source));
    }

    /// <summary>
    /// アナライザーを走らせ、報告された診断を返す。
    /// </summary>
    private static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
        Document document,
        DiagnosticAnalyzer analyzer,
        CancellationToken cancellationToken)
    {
        var compilation = await document.Project
            .GetCompilationAsync(cancellationToken)
            .ConfigureAwait(false);

        var compileErrors = compilation!.GetDiagnostics(cancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToImmutableArray();

        Assert.IsTrue(
            compileErrors.IsEmpty,
            "埋め込みソースにコンパイルエラーがある: " + string.Join("; ", compileErrors.Select(static d => d.ToString())));

        return await compilation
            .WithAnalyzers([analyzer])
            .GetAnalyzerDiagnosticsAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// <paramref name="diagnostic"/> に対して <paramref name="codeFixProvider"/> が登録したアクションを返す。
    /// </summary>
    private static async Task<ImmutableArray<CodeAction>> RegisterCodeFixesAsync(
        Document document,
        CodeFixProvider codeFixProvider,
        Diagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        var actions = new List<CodeAction>();

        var codeFixContext = new CodeFixContext(
            document,
            diagnostic,
            (action, _) => actions.Add(action),
            cancellationToken);

        await codeFixProvider
            .RegisterCodeFixesAsync(codeFixContext)
            .ConfigureAwait(false);

        return [.. actions];
    }
}
