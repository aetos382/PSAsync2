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
/// マーカー属性を付けた <c>partial</c> 型に対して、同期メンバから対応する <c>*Async</c> メソッドを呼び出す
/// オーバーライドを生成する Source Generator。
/// </summary>
/// <remarks>
/// <para>
/// <c>[AsyncCmdlet]</c> 付き cmdlet では、同期フェーズ (<c>BeginProcessing</c> / <c>ProcessRecord</c> /
/// <c>EndProcessing</c>) から対応する <c>*Async</c> メソッドを呼ぶ <c>this.RunAsyncMethod(this.XxxAsync)</c> と、
/// 旧環境での <c>StopProcessing</c> → <c>this.StopAsyncMethods()</c> を生成する。生成はフェーズごとに独立して
/// 判定する。トリガは「利用者が <c>{Phase}Async</c> (<c>PSTask</c> 返し) を書いているか」で、書いているフェーズに
/// だけ同期側のオーバーライドを生成する。利用者が同期フェーズ (<c>{Phase}()</c>) を自分でオーバーライドしている
/// 場合は、そのフェーズの生成をスキップする (<c>partial</c> メソッドの重複定義 = CS0111 を避けるため。同時に、
/// 同期処理だけ必要でカスタム実装するスタイルを尊重する)。
/// </para>
/// <para>
/// <c>[AsyncCmdletProvider]</c> 付きプロバイダーでは、<c>StopProcessing</c> → <c>this.StopAsyncMethods()</c> の
/// オーバーライドのみを生成する。<c>CmdletProvider</c> は <c>PipelineStopToken</c> を
/// 持たず、エンジンによる自動吸収の経路も無いため、<c>StopProcessing</c> がキャンセルを反映する唯一の経路であり、
/// 全環境で必須になる (cmdlet と違い環境で分岐しない)。フェーズフックは呼び出し位置が固定でなくシグネチャも
/// 一様でないため生成対象にしない (利用者が <c>RunAsyncMethod</c> を直接呼ぶ)。利用者が <c>StopProcessing</c> を
/// 自分でオーバーライドしていれば生成をスキップする。
/// </para>
/// <para>
/// 属性なしの <c>this.RunAsyncMethod(...)</c> 直呼び (目標 6) はこの Generator と無関係に従来どおり動作する。
/// cmdlet で同一フェーズに <c>{Phase}Async</c> と手書き同期版が両方あって非同期側が呼ばれなくなるケースは、
/// <see cref="AsyncCmdletAnalyzer"/> の PSA1006 が拾う (手書き側が自分で呼んでいれば警告しない)。
/// </para>
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class AsyncCmdletGenerator :
    IIncrementalGenerator
{
    /// <summary>cmdlet 向けの生成を起動するマーカー属性のメタデータ名。</summary>
    private const string AsyncCmdletAttributeName = "PSAsync2.AsyncCmdletAttribute";

    /// <summary>プロバイダー向けの生成を起動するマーカー属性のメタデータ名。</summary>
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
    /// StopProcessing オーバーライドの要否) を抽出する。生成すべきものが何も無ければ <c>null</c> を返す。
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

        // partial でなければメンバを追記できない (入れ子なら外側の型もすべて partial である必要がある)。
        // ジェネリック型はインスタンス化できず cmdlet になれない。誤用は Analyzer 側の責務なので、ここでは黙って何もしない。
        if (!CanGenerateFor(typeSymbol))
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;

        // Cmdlet を継承していなければ生成対象外 (属性の誤付与)。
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
            // 生成すべきフェーズが 1 つも無ければ StopProcessing だけ生成する意味も無い。
            return null;
        }

        // 旧環境 (PipelineStopToken を持たない) で、利用者が StopProcessing を自分でオーバーライドしていなければ、
        // 停止をキャンセルへ波及させる StopProcessing のオーバーライドを生成する。新環境では PipelineStopToken 自動吸収で不要。
        var generateStopProcessing =
            !CmdletSymbols.HasPipelineStopToken(compilation) &&
            !DeclaresSyncMember(typeSymbol, WellKnownTypeNames.StopProcessing);

        return CreateTarget(
            typeSymbol,
            generateBegin: beginPhase,
            generateProcess: processPhase,
            generateEnd: endPhase,
            generateStopProcessing: generateStopProcessing);
    }

    /// <summary>
    /// <c>[AsyncCmdletProvider]</c> 付きクラス 1 件から、生成に必要な情報を抽出する。プロバイダーでは
    /// <c>StopProcessing</c> → <c>this.StopAsyncMethods()</c> のオーバーライド<b>のみ</b>を生成する。生成すべきものが
    /// 無ければ <c>null</c> を返す。
    /// </summary>
    /// <remarks>
    /// cmdlet と違い環境で分岐しない。<c>CmdletProvider</c> は
    /// <c>PipelineStopToken</c> を持たず、その自動吸収の経路も無いため、<c>StopProcessing</c> がキャンセルを
    /// 反映する唯一の経路であり、全環境 (net10.0 を含む) で必須になる。よって
    /// <see cref="CmdletSymbols.HasPipelineStopToken"/> は見ない。フェーズフックは呼び出し位置が固定でなく
    /// シグネチャも一様でないため生成対象にしない (利用者が <c>RunAsyncMethod</c> を直接呼ぶ)。
    /// プロバイダーインスタンスは操作ごとに使い捨てられ、<c>StopProcessing</c> は 1 操作につき高々一度しか
    /// 呼ばれないため、cmdlet と同じ寿命モデルで扱ってよい。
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

        // partial でなければメンバを追記できない (入れ子なら外側の型もすべて partial である必要がある)。
        // ジェネリック型はインスタンス化できずプロバイダーになれない。誤用は Analyzer 側の責務なので、ここでは黙って何もしない。
        if (!CanGenerateFor(typeSymbol))
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;

        // CmdletProvider を継承していなければ生成対象外 (属性の誤付与)。
        if (!CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.CmdletProvider, typeSymbol))
        {
            return null;
        }

        // 利用者が StopProcessing を自分でオーバーライドしていれば、重複定義 (CS0111) を避けて生成しない。
        if (DeclaresSyncMember(typeSymbol, WellKnownTypeNames.StopProcessing))
        {
            return null;
        }

        return CreateTarget(
            typeSymbol,
            generateBegin: false,
            generateProcess: false,
            generateEnd: false,
            generateStopProcessing: true);
    }

    /// <summary>
    /// この型に生成したメンバを追記できるか (= 生成物が正しくコンパイルできるか) を判定する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>partial</c> は入れ子の外側すべてに必要。</b> 生成側は外側の型も <c>partial</c> として書き出すため、
    /// 利用者側の外側宣言に <c>partial</c> が無いと CS0260 になる。よって外側を遡って全段が <c>partial</c> で
    /// あることを確かめる。
    /// </para>
    /// <para>
    /// <b>ジェネリック型は生成対象にしない。</b> PowerShell の型探索 (<c>InitialSessionState</c>) は
    /// アセンブリの公開型のうちインスタンス化できるものだけを cmdlet / プロバイダーとして受け付けるため、
    /// 開いたジェネリック型は cmdlet になれない。生成しても無意味なので除外する
    /// (型引数を書き出す必要も無くなる)。外側にジェネリック型があるケースも同様。
    /// </para>
    /// </remarks>
    private static bool CanGenerateFor(
        INamedTypeSymbol typeSymbol)
    {
        for (var current = typeSymbol; current is not null; current = current.ContainingType)
        {
            if (!CmdletSymbols.IsPartial(current) || !current.TypeParameters.IsEmpty)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 生成に必要な情報を <see cref="GenerationTarget"/> にまとめる。入れ子型なら、外側の型を外側から内側の順に
    /// 並べた名前の列を持たせる (生成側でその分だけ <c>partial</c> の入れ物を書き出す)。
    /// </summary>
    private static GenerationTarget CreateTarget(
        INamedTypeSymbol typeSymbol,
        bool generateBegin,
        bool generateProcess,
        bool generateEnd,
        bool generateStopProcessing)
    {
        var containingTypes = ImmutableArray.CreateBuilder<ContainingType>();

        for (var outer = typeSymbol.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            containingTypes.Insert(0, new ContainingType(GetTypeKeyword(outer), outer.Name));
        }

        return new GenerationTarget(
            Namespace: typeSymbol.ContainingNamespace.IsGlobalNamespace
                ? null
                : typeSymbol.ContainingNamespace.ToDisplayString(),
            ContainingTypes: new EquatableArray<ContainingType>(containingTypes.ToImmutable()),
            TypeName: typeSymbol.Name,
            GenerateBegin: generateBegin,
            GenerateProcess: generateProcess,
            GenerateEnd: generateEnd,
            GenerateStopProcessing: generateStopProcessing);
    }

    /// <summary>
    /// <paramref name="typeSymbol"/> の宣言に使うキーワード (<c>class</c> / <c>struct</c> / <c>interface</c> /
    /// <c>record</c> / <c>record struct</c>) を返す。
    /// </summary>
    /// <remarks>
    /// 入れ子の外側の型は <c>class</c> とは限らない。<c>partial</c> 宣言では型の種類が一致していなければ
    /// CS0261 になるため、入れ物を書き出すときは元の宣言と同じキーワードを使う必要がある。
    /// </remarks>
    private static string GetTypeKeyword(
        INamedTypeSymbol typeSymbol)
    {
        return typeSymbol.TypeKind switch
        {
            TypeKind.Struct => typeSymbol.IsRecord ? "record struct" : "struct",
            TypeKind.Interface => "interface",
            _ => typeSymbol.IsRecord ? "record" : "class",
        };
    }

    /// <summary>
    /// あるフェーズについて、同期側のオーバーライドを生成すべきかを判定する。利用者が <c>{Phase}Async</c> を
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
    /// <c>PSTask</c> を返すメソッドを宣言しているかを判定する。
    /// </summary>
    /// <remarks>
    /// <c>PSTask&lt;T&gt;</c> 返しは<b>受け付けない</b> (<see cref="CmdletSymbols.IsPSTaskVoidType"/>)。同期フェーズは
    /// <c>void</c> で戻り値の行き先が無く、生成コードが <c>RunAsyncMethod&lt;T&gt;</c> に束縛されて値が黙って捨てられる
    /// ため。認識しないシグネチャとして <see cref="AsyncCmdletAnalyzer"/> の PSA1009 が報告する。
    /// </remarks>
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
                CmdletSymbols.IsCancellationTokenType(method.Parameters[0].Type, compilation) &&
                CmdletSymbols.IsPSTaskVoidType(method.ReturnType, compilation));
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
    /// 抽出した <paramref name="target"/> からソースを生成し、コンパイルに追加する。
    /// </summary>
    /// <remarks>
    /// 入れ子型の場合、対象の型だけを書いても外側の型の中に置けないので、外側の型も <c>partial</c> の入れ物として
    /// 外側から順に書き出す。<c>partial</c> 宣言では修飾子やアクセシビリティ・基底型の再記述が不要なので、
    /// 入れ物は型名だけで足りる (ただし利用者側の宣言も <c>partial</c> でなければ CS0260 になるため、
    /// 生成の可否は <see cref="CanGenerateFor"/> で外側まで遡って確かめてある)。
    /// </remarks>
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

        // 入れ子型なら、外側の型を外側から順に partial の入れ物として開く。
        foreach (var containingType in target.ContainingTypes)
        {
            builder
                .Append(indent)
                .Append("partial ")
                .Append(containingType.Keyword)
                .Append(' ')
                .Append(containingType.Name)
                .AppendLine();
            builder.Append(indent).AppendLine("{");
            indent += "    ";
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

        // 開いた入れ物を内側から閉じる。
        for (var i = 0; i < target.ContainingTypes.Count; ++i)
        {
            indent = indent.Substring(4);
            builder.Append(indent).AppendLine("}");
        }

        if (target.Namespace is not null)
        {
            builder.AppendLine("}");
        }

        context.AddSource(GetHintName(target), SourceText.From(builder.ToString(), Encoding.UTF8));
    }

    /// <summary>
    /// 生成ファイルのヒント名 (プロジェクト内で一意でなければならない) を作る。
    /// </summary>
    /// <remarks>
    /// 名前空間・外側の型・対象の型をすべて連ねる。外側の型を含めないと、別々の型の中の同名の入れ子型
    /// (<c>A.C</c> と <c>B.C</c>) でヒント名が衝突する。
    /// </remarks>
    private static string GetHintName(
        GenerationTarget target)
    {
        var builder = new StringBuilder();

        if (target.Namespace is not null)
        {
            builder.Append(target.Namespace).Append('.');
        }

        foreach (var containingType in target.ContainingTypes)
        {
            builder.Append(containingType.Name).Append('.');
        }

        return builder.Append(target.TypeName).Append(".g.cs").ToString();
    }

    /// <summary>
    /// 同期フェーズ 1 つ分のオーバーライド (<c>protected override void {Phase}() =&gt; this.RunAsyncMethod(this.{Phase}Async);</c>) を書き出す。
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
    /// 旧環境向けの <c>StopProcessing</c> のオーバーライド (<c>protected override void StopProcessing() =&gt; this.StopAsyncMethods();</c>) を書き出す。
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
    /// <param name="Namespace">対象の型を包む名前空間。グローバル名前空間なら <c>null</c>。</param>
    /// <param name="ContainingTypes">
    /// 入れ子型の場合、対象を包む外側の型を<b>外側から内側の順</b>に並べたもの。入れ子でなければ空。
    /// </param>
    /// <param name="TypeName">対象の型の名前。</param>
    /// <param name="GenerateBegin"><c>BeginProcessing</c> のオーバーライドを生成するか。</param>
    /// <param name="GenerateProcess"><c>ProcessRecord</c> のオーバーライドを生成するか。</param>
    /// <param name="GenerateEnd"><c>EndProcessing</c> のオーバーライドを生成するか。</param>
    /// <param name="GenerateStopProcessing"><c>StopProcessing</c> のオーバーライドを生成するか。</param>
    private sealed record GenerationTarget(
        string? Namespace,
        EquatableArray<ContainingType> ContainingTypes,
        string TypeName,
        bool GenerateBegin,
        bool GenerateProcess,
        bool GenerateEnd,
        bool GenerateStopProcessing);

    /// <summary>
    /// 入れ子の対象を包む外側の型 1 つ分の情報。
    /// </summary>
    /// <param name="Keyword">
    /// 宣言に使うキーワード (<c>class</c> / <c>struct</c> / <c>interface</c> / <c>record</c> / <c>record struct</c>)。
    /// <c>partial</c> 宣言では型の種類が一致していなければ CS0261 になるため保持する。
    /// </param>
    /// <param name="Name">型の名前。</param>
    private sealed record ContainingType(
        string Keyword,
        string Name);
}
