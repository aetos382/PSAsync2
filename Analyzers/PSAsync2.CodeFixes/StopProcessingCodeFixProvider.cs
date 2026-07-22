using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;

namespace PSAsync2.CodeFixes;

/// <summary>
/// 層 3（古い環境で継承しない利用者）向けに、<c>StopProcessing</c> から
/// <c>StopAsyncMethods(this)</c> を呼ぶ配線を自動生成する CodeFix。
/// </summary>
/// <remarks>
/// 対応する診断・修正内容は設計文書 §9.4 を参照。修正ロジックは実装時に追加する。
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(StopProcessingCodeFixProvider))]
[Shared]
public sealed class StopProcessingCodeFixProvider :
    CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => [];

    /// <inheritdoc />
    public override FixAllProvider? GetFixAllProvider()
    {
        return WellKnownFixAllProviders.BatchFixer;
    }

    /// <inheritdoc />
    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        return Task.CompletedTask;
    }
}
