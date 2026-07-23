using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace PSAsync2.Analyzers;

/// <summary>
/// マーカー属性を付けた <c>partial</c> 型に対して、同期メンバから対応する <c>*Async</c> メソッドへの配線を
/// 生成する Source Generator。
/// </summary>
/// <remarks>
/// <para>
/// <c>[AsyncCmdlet]</c> 付き cmdlet では、同期フェーズ (<c>BeginProcessing</c> / <c>ProcessRecord</c> /
/// <c>EndProcessing</c>) から対応する <c>*Async</c> メソッドへの <c>this.RunAsyncMethod(this.XxxAsync)</c> 配線と、
/// 旧環境での <c>StopProcessing</c> → <c>this.StopAsyncMethods()</c> 配線を生成する。生成はフェーズごとに独立して
/// 判定する。トリガは「利用者が <c>{Phase}Async</c> (<c>PSTask</c> 返し) を書いているか」で、書いているフェーズに
/// だけ同期側の配線を生成する。利用者が同期フェーズ (<c>{Phase}()</c>) を自分でオーバーライドしている場合は、
/// そのフェーズの生成をスキップする (<c>partial</c> メソッドの重複定義 = CS0111 を避けるため。同時に、同期処理
/// だけ必要でカスタム実装するスタイルを尊重する)。
/// </para>
/// <para>
/// <c>[AsyncCmdletProvider]</c> 付きプロバイダーでは、<c>StopProcessing</c> → <c>this.StopAsyncMethods()</c> 配線
/// のみを生成する。<c>CmdletProvider</c> は <c>PipelineStopToken</c> を
/// 持たず、エンジンによる自動吸収の経路も無いため、<c>StopProcessing</c> がキャンセルを反映する唯一の経路であり、
/// 全環境で必須になる (cmdlet と違い環境で分岐しない)。フェーズフックは配線点が固定でなくシグネチャも一様でない
/// ため生成対象にしない (利用者が <c>RunAsyncMethod</c> 直呼びで配線する)。利用者が <c>StopProcessing</c> を
/// 自分でオーバーライドしていれば生成をスキップする。
/// </para>
/// <para>
/// 属性なしの <c>this.RunAsyncMethod(...)</c> 直呼び (目標 6) はこの Generator と無関係に従来どおり動作する。
/// cmdlet で同一フェーズに <c>{Phase}Async</c> と手書き同期版が両方あるとき配線が死ぬケースは、
/// <see cref="AsyncCmdletAnalyzer"/> の PSA1006 が拾う (手動で正しく配線していれば警告しない)。
/// </para>
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class AsyncCmdletGenerator :
    IIncrementalGenerator
{
    /// <summary>cmdlet 向けの配線を起動するマーカー属性のメタデータ名。</summary>
    private const string AsyncCmdletAttributeName = "PSAsync2.AsyncCmdletAttribute";

    /// <summary>プロバイダー向けの配線を起動するマーカー属性のメタデータ名。</summary>
    private const string AsyncCmdletProviderAttributeName = "PSAsync2.AsyncCmdletProviderAttribute";

    /// <inheritdoc />
    public void Initialize(
        IncrementalGeneratorInitializationContext context)
    {
        var cmdletTargets = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AsyncCmdletAttributeName,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, cancellationToken) => GetCmdletTarget(ctx, cancellationToken))
            .Where(static target => target is not null)
            .Select(static (target, _) => target!);

        var providerTargets = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AsyncCmdletProviderAttributeName,
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, cancellationToken) => GetProviderTarget(ctx, cancellationToken))
            .Where(static target => target is not null)
            .Select(static (target, _) => target!);

        context.RegisterSourceOutput(cmdletTargets, static (ctx, target) => Emit(ctx, target));
        context.RegisterSourceOutput(providerTargets, static (ctx, target) => Emit(ctx, target));
    }

    /// <summary>
    /// <c>[AsyncCmdlet]</c> 付きクラス 1 件から、生成に必要な情報 (名前空間・型名・生成すべきフェーズ・
    /// StopProcessing 配線の要否) を抽出する。生成すべきものが何も無ければ <c>null</c> を返す。
    /// </summary>
    private static GenerationTarget? GetCmdletTarget(
        GeneratorAttributeSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (context.TargetSymbol is not INamedTypeSymbol typeSymbol)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var classDeclaration = (ClassDeclarationSyntax)context.TargetNode;

        // partial でなければメンバを追記できない。誤用は Analyzer 側の責務なので、ここでは黙って何もしない。
        if (!classDeclaration.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;

        // Cmdlet を継承していなければ配線対象外 (属性の誤付与)。
        if (!CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.Cmdlet, typeSymbol))
        {
            return null;
        }

        var beginPhase = ShouldGeneratePhase(compilation, typeSymbol, WellKnownTypeNames.BeginProcessingAsync, WellKnownTypeNames.BeginProcessing);
        var processPhase = ShouldGeneratePhase(compilation, typeSymbol, WellKnownTypeNames.ProcessRecordAsync, WellKnownTypeNames.ProcessRecord);
        var endPhase = ShouldGeneratePhase(compilation, typeSymbol, WellKnownTypeNames.EndProcessingAsync, WellKnownTypeNames.EndProcessing);

        var anyPhase = beginPhase || processPhase || endPhase;

        if (!anyPhase)
        {
            // 配線すべきフェーズが 1 つも無ければ StopProcessing だけ生成する意味も無い。
            return null;
        }

        // 旧環境 (PipelineStopToken を持たない) で、利用者が StopProcessing を自分でオーバーライドしていなければ、
        // 停止をキャンセルへ波及させる StopProcessing 配線を生成する。新環境では PipelineStopToken 自動吸収で不要。
        var generateStopProcessing =
            !CmdletSymbols.HasPipelineStopToken(compilation) &&
            !DeclaresSyncMember(typeSymbol, WellKnownTypeNames.StopProcessing);

        return new GenerationTarget(
            Namespace: typeSymbol.ContainingNamespace.IsGlobalNamespace
                ? null
                : typeSymbol.ContainingNamespace.ToDisplayString(),
            TypeName: typeSymbol.Name,
            GenerateBegin: beginPhase,
            GenerateProcess: processPhase,
            GenerateEnd: endPhase,
            GenerateStopProcessing: generateStopProcessing);
    }

    /// <summary>
    /// <c>[AsyncCmdletProvider]</c> 付きクラス 1 件から、生成に必要な情報を抽出する。プロバイダーでは
    /// <c>StopProcessing</c> → <c>this.StopAsyncMethods()</c> 配線<b>のみ</b>を生成する。生成すべきものが
    /// 無ければ <c>null</c> を返す。
    /// </summary>
    /// <remarks>
    /// cmdlet と違い環境で分岐しない。<c>CmdletProvider</c> は
    /// <c>PipelineStopToken</c> を持たず、その自動吸収の経路も無いため、<c>StopProcessing</c> がキャンセルを
    /// 反映する唯一の経路であり、全環境 (net10.0 を含む) で必須になる。よって
    /// <see cref="CmdletSymbols.HasPipelineStopToken"/> は見ない。フェーズフックは配線点が固定でなく
    /// シグネチャも一様でないため生成対象にしない (利用者が <c>RunAsyncMethod</c> 直呼びで配線する)。
    /// プロバイダーインスタンスは操作ごとに使い捨てられ、<c>StopProcessing</c> は 1 操作につき高々一度しか
    /// 呼ばれないため、cmdlet と同じ寿命モデルで配線してよい。
    /// </remarks>
    private static GenerationTarget? GetProviderTarget(
        GeneratorAttributeSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (context.TargetSymbol is not INamedTypeSymbol typeSymbol)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var classDeclaration = (ClassDeclarationSyntax)context.TargetNode;

        // partial でなければメンバを追記できない。誤用は Analyzer 側の責務なので、ここでは黙って何もしない。
        if (!classDeclaration.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;

        // CmdletProvider を継承していなければ配線対象外 (属性の誤付与)。
        if (!CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.CmdletProvider, typeSymbol))
        {
            return null;
        }

        // 利用者が StopProcessing を自分でオーバーライドしていれば、重複定義 (CS0111) を避けて生成しない。
        if (DeclaresSyncMember(typeSymbol, WellKnownTypeNames.StopProcessing))
        {
            return null;
        }

        return new GenerationTarget(
            Namespace: typeSymbol.ContainingNamespace.IsGlobalNamespace
                ? null
                : typeSymbol.ContainingNamespace.ToDisplayString(),
            TypeName: typeSymbol.Name,
            GenerateBegin: false,
            GenerateProcess: false,
            GenerateEnd: false,
            GenerateStopProcessing: true);
    }

    /// <summary>
    /// あるフェーズについて、同期側の配線を生成すべきかを判定する。利用者が <c>{Phase}Async</c> を
    /// 宣言していて、かつ同期 <c>{Phase}()</c> を自分で宣言していない場合にだけ生成する。
    /// </summary>
    private static bool ShouldGeneratePhase(
        Compilation compilation,
        INamedTypeSymbol typeSymbol,
        string asyncMethodName,
        string syncMethodName)
    {
        return DeclaresAsyncPhase(compilation, typeSymbol, asyncMethodName)
            && !DeclaresSyncMember(typeSymbol, syncMethodName);
    }

    /// <summary>
    /// この型が <paramref name="asyncMethodName"/> という名前の、<c>CancellationToken</c> を 1 つ受け取り
    /// <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返すメソッドを宣言しているかを判定する。
    /// </summary>
    private static bool DeclaresAsyncPhase(
        Compilation compilation,
        INamedTypeSymbol typeSymbol,
        string asyncMethodName)
    {
        return typeSymbol
            .GetMembers(asyncMethodName)
            .OfType<IMethodSymbol>()
            .Any(method =>
                method.Parameters.Length == 1 &&
                method.Parameters[0].Type is INamedTypeSymbol { Name: "CancellationToken" } &&
                CmdletSymbols.IsPSTaskType(method.ReturnType, compilation));
    }

    /// <summary>
    /// この型が <paramref name="methodName"/> という名前の (引数無しの) メソッドを自分で宣言しているかを判定する。
    /// 同期フェーズ (<c>ProcessRecord</c> など) や <c>StopProcessing</c> の手書きオーバーライド検出に使う。
    /// </summary>
    private static bool DeclaresSyncMember(
        INamedTypeSymbol typeSymbol,
        string methodName)
    {
        return typeSymbol
            .GetMembers(methodName)
            .OfType<IMethodSymbol>()
            .Any(static method => method.Parameters.IsEmpty);
    }

    /// <summary>
    /// 抽出した <paramref name="target"/> から配線ソースを生成し、コンパイルに追加する。
    /// </summary>
    private static void Emit(
        SourceProductionContext context,
        GenerationTarget target)
    {
        var builder = new StringBuilder();

        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("#nullable enable");
        builder.AppendLine();

        var indent = string.Empty;

        if (target.Namespace is not null)
        {
            builder.Append("namespace ").Append(target.Namespace).AppendLine();
            builder.AppendLine("{");
            indent = "    ";
        }

        builder.Append(indent).Append("partial class ").Append(target.TypeName).AppendLine();
        builder.Append(indent).AppendLine("{");

        var memberIndent = indent + "    ";

        if (target.GenerateBegin)
        {
            AppendPhase(builder, memberIndent, WellKnownTypeNames.BeginProcessing, WellKnownTypeNames.BeginProcessingAsync);
        }

        if (target.GenerateProcess)
        {
            AppendPhase(builder, memberIndent, WellKnownTypeNames.ProcessRecord, WellKnownTypeNames.ProcessRecordAsync);
        }

        if (target.GenerateEnd)
        {
            AppendPhase(builder, memberIndent, WellKnownTypeNames.EndProcessing, WellKnownTypeNames.EndProcessingAsync);
        }

        if (target.GenerateStopProcessing)
        {
            AppendStopProcessing(builder, memberIndent);
        }

        builder.Append(indent).AppendLine("}");

        if (target.Namespace is not null)
        {
            builder.AppendLine("}");
        }

        var hintName = target.Namespace is null
            ? $"{target.TypeName}.g.cs"
            : $"{target.Namespace}.{target.TypeName}.g.cs";

        context.AddSource(hintName, SourceText.From(builder.ToString(), Encoding.UTF8));
    }

    /// <summary>
    /// 同期フェーズ 1 つ分の配線 (<c>protected override void {Phase}() =&gt; this.RunAsyncMethod(this.{Phase}Async);</c>) を書き出す。
    /// </summary>
    private static void AppendPhase(
        StringBuilder builder,
        string indent,
        string syncMethodName,
        string asyncMethodName)
    {
        builder
            .Append(indent)
            .Append("[global::System.CodeDom.Compiler.GeneratedCode(\"PSAsync2.Analyzers\", null)]")
            .AppendLine();
        builder
            .Append(indent)
            .Append("protected override void ")
            .Append(syncMethodName)
            .Append("() => global::PSAsync2.CmdletExtensions.RunAsyncMethod(this, this.")
            .Append(asyncMethodName)
            .Append(");")
            .AppendLine();
        builder.AppendLine();
    }

    /// <summary>
    /// 旧環境向けの <c>StopProcessing</c> 配線 (<c>protected override void StopProcessing() =&gt; this.StopAsyncMethods();</c>) を書き出す。
    /// </summary>
    private static void AppendStopProcessing(
        StringBuilder builder,
        string indent)
    {
        builder
            .Append(indent)
            .Append("[global::System.CodeDom.Compiler.GeneratedCode(\"PSAsync2.Analyzers\", null)]")
            .AppendLine();
        builder
            .Append(indent)
            .Append("protected override void ")
            .Append(WellKnownTypeNames.StopProcessing)
            .Append("() => global::PSAsync2.CmdletExtensions.StopAsyncMethods(this);")
            .AppendLine();
        builder.AppendLine();
    }

    /// <summary>
    /// 1 つの <c>[AsyncCmdlet]</c> partial クラスについて、生成に必要な情報を保持する不変レコード。
    /// </summary>
    private sealed record GenerationTarget(
        string? Namespace,
        string TypeName,
        bool GenerateBegin,
        bool GenerateProcess,
        bool GenerateEnd,
        bool GenerateStopProcessing);
}
