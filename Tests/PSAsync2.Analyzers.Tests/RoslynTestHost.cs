using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PSAsync2.Analyzers.Tests;

/// <summary>
/// Roslyn コンポーネント（Source Generator / Analyzer / Suppressor）を
/// <c>Microsoft.CodeAnalysis.*.Testing</c> の Verifier を使わず手動で駆動するためのヘルパー。
/// </summary>
/// <remarks>着手順・方針は設計文書 §9.5 を参照。</remarks>
internal static class RoslynTestHost
{
    /// <summary>
    /// ソース文字列から C# コンパイルを生成する。BCL 参照は <c>Basic.Reference.Assemblies</c> が供給する
    /// net10.0 の参照アセンブリ一式を使い、テストホストのランタイムに依存しない決定論的な参照集合にする。
    /// </summary>
    /// <remarks>
    /// PowerShell（<c>System.Management.Automation</c>）の参照はここには含めない。層 1 の機能検出
    /// （<c>Cmdlet.PipelineStopToken</c> の有無、設計文書 §9.4）を新旧両環境で検証するには、呼び出し側が
    /// <paramref name="additionalReferences" /> で狙った PowerShell 参照を重ねる。
    /// </remarks>
    public static CSharpCompilation CreateCompilation(
        string source,
        string assemblyName = "Tests",
        params MetadataReference[] additionalReferences)
    {
        return CreateCompilation([source], assemblyName, additionalReferences);
    }

    /// <summary>
    /// 複数のソース文字列（それぞれ別のファイルに相当）から C# コンパイルを生成する。
    /// </summary>
    /// <remarks>
    /// <c>partial</c> 型の宣言が複数ファイルに分かれている状況を再現するために使う。Analyzer が宣言単位ではなく
    /// シンボル単位で型を見ていることの検証には、1 つのソース文字列では不足で、ツリーを分ける必要がある。
    /// </remarks>
    public static CSharpCompilation CreateCompilation(
        string[] sources,
        string assemblyName = "Tests",
        params MetadataReference[] additionalReferences)
    {
        var syntaxTrees = sources.Select(static source => CSharpSyntaxTree.ParseText(source));

        var references = Basic.Reference.Assemblies.Net100.References.All
            .Cast<MetadataReference>()
            .Concat(additionalReferences);

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);

        return CSharpCompilation.Create(
            assemblyName,
            syntaxTrees,
            references,
            options);
    }

    /// <summary>
    /// インクリメンタルジェネレーターを 1 回走らせ、実行結果を返す。
    /// </summary>
    public static GeneratorDriverRunResult RunGenerator(
        IIncrementalGenerator generator,
        Compilation compilation)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);

        driver = driver.RunGenerators(compilation);

        return driver.GetRunResult();
    }

    /// <summary>
    /// アナライザーを走らせ、報告された診断を返す。
    /// </summary>
    public static Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
        DiagnosticAnalyzer analyzer,
        Compilation compilation,
        CancellationToken cancellationToken = default)
    {
        return RunAnalyzersAsync(compilation, [analyzer], cancellationToken);
    }

    /// <summary>
    /// 複数のアナライザー (<see cref="DiagnosticSuppressor"/> を含む) を同時に走らせ、報告された診断を返す。
    /// </summary>
    /// <remarks>
    /// <see cref="DiagnosticSuppressor"/> による抑制を検証するには、抑制対象の診断を出すアナライザーと
    /// Suppressor を同じ呼び出しに渡す。既定の <c>GetAnalyzerDiagnosticsAsync</c> は抑制済み診断を返さないため、
    /// <see cref="CompilationWithAnalyzersOptions.ReportSuppressedDiagnostics"/> を有効にして抑制済みのものも
    /// 受け取り、<see cref="Diagnostic.IsSuppressed"/> で判別できるようにする。
    /// </remarks>
    public static async Task<ImmutableArray<Diagnostic>> RunAnalyzersAsync(
        Compilation compilation,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        CancellationToken cancellationToken = default)
    {
        var options = new CompilationWithAnalyzersOptions(
            options: new AnalyzerOptions([]),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);

        var withAnalyzers = compilation.WithAnalyzers(analyzers, options);

        return await withAnalyzers
            .GetAnalyzerDiagnosticsAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
