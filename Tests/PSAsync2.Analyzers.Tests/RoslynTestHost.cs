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
        var syntaxTree = CSharpSyntaxTree.ParseText(source);

        var references = Basic.Reference.Assemblies.Net100.References.All
            .Cast<MetadataReference>()
            .Concat(additionalReferences);

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);

        return CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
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
    public static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
        DiagnosticAnalyzer analyzer,
        Compilation compilation,
        CancellationToken cancellationToken = default)
    {
        var withAnalyzers = compilation.WithAnalyzers([analyzer]);

        return await withAnalyzers
            .GetAnalyzerDiagnosticsAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
