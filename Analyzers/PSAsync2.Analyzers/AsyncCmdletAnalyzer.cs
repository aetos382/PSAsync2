using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PSAsync2.Analyzers;

/// <summary>
/// PSAsync2 を使う <c>Cmdlet</c> / <c>CmdletProvider</c> の停止 (<c>StopProcessing</c>) 処理の欠落と、
/// <c>PSTask</c> 文脈での冗長な <c>ConfigureAwait</c> を検出する <see cref="DiagnosticAnalyzer"/>。
/// </summary>
/// <remarks>
/// <para>
/// 検出する診断 (設計文書 §9.4)。層 1 (PS 7.6+ で <c>PipelineStopToken</c> が自動吸収される環境) が使えるかは
/// TargetFramework 文字列ではなく <c>Cmdlet.PipelineStopToken</c> の実在という<b>メタデータの機能検出</b>で判定する。
/// </para>
/// <list type="bullet">
/// <item><b>PSA1001</b>: 旧環境で <c>RunAsyncMethod(this, …)</c> を使う <c>Cmdlet</c> が <c>StopProcessing</c> をオーバーライドしていない。</item>
/// <item><b>PSA1002</b>: <c>StopProcessing</c> をオーバーライドしているが本体で <c>StopAsyncMethods(this)</c> を呼んでいない。</item>
/// <item><b>PSA1003</b>: <c>RunAsyncMethod(this, …)</c> を使う <c>CmdletProvider</c> が <c>StopProcessing</c> をオーバーライドしていない (全環境で必須)。</item>
/// <item><b>PSA1004</b>: <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返す async 関数内の await に冗長な <c>ConfigureAwait</c> を付けている。</item>
/// <item><b>PSA1005</b>: <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を継承しているのに <c>*Async</c> メソッドを 1 つもオーバーライドしていない。</item>
/// <item><b>PSA1006</b>: <c>[AsyncCmdlet]</c> 型で、あるフェーズの <c>{Phase}Async</c> と手書き同期 <c>{Phase}()</c> が両方あり、同期側が <c>RunAsyncMethod</c> を呼ばず <c>{Phase}Async</c> が死んでいる。</item>
/// <item><b>PSA1007</b>: マーカー属性付きの型 (または入れ子の外側の型) が <c>partial</c> でない。</item>
/// <item><b>PSA1008</b>: マーカー属性付きの型 (または入れ子の外側の型) がジェネリックである。</item>
/// <item><b>PSA1009</b>: <c>[AsyncCmdlet]</c> 型に <c>{Phase}Async</c> という名前のメソッドがあるが、認識されるシグネチャのオーバーロードが 1 つも無い。</item>
/// <item><b>PSA1010</b>: <c>[AsyncCmdlet]</c> が付いているのに、認識される <c>{Phase}Async</c> の宣言が 1 つも無い。</item>
/// <item><b>PSA1011</b>: マーカー属性が対応する基底型を継承していない型に付いている。</item>
/// <item><b>PSA1012</b> (Hidden): <c>[AsyncCmdlet]</c> 型で、あるフェーズを非同期化していない (雛形追加の CodeFix を出すためだけの診断)。</item>
/// </list>
/// <para>
/// PSA1007〜PSA1012 は <see cref="AsyncCmdletGenerator"/> が生成条件を満たさない型に対して黙って何もしない
/// (無言スキップ) 挙動を表面化する診断で、<see cref="AnalyzeGeneratorTrigger"/> が担当する。
/// <b>いずれも「マーカー属性が付いている型」に閉じる</b> — 属性を付けた時点で「Generator に生成させる」意図が表明されており、
/// 利用者の意図を推測せずに「表明された意図と実際の挙動の食い違い」だけを指摘できる。
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AsyncCmdletAnalyzer :
    DiagnosticAnalyzer
{
    /// <summary>
    /// PSA1012 の診断が <see cref="Diagnostic.Properties"/> に載せる、追加すべき非同期フェーズメソッドの名前のキー。
    /// </summary>
    /// <remarks>
    /// 1 つの型に最大 3 件 (フェーズの数) の PSA1012 が付くため、CodeFix
    /// (<c>AddAsyncPhaseCodeFixProvider</c>) はどのフェーズの修正かをここから取る
    /// (メッセージ文字列の解析に頼らない。文言はローカライズで変わる)。
    /// </remarks>
    internal const string AsyncMethodNameProperty = "AsyncMethodName";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.StopProcessingNotWired,
        DiagnosticDescriptors.StopAsyncMethodsNotCalled,
        DiagnosticDescriptors.ProviderStopProcessingRequired,
        DiagnosticDescriptors.RedundantConfigureAwait,
        DiagnosticDescriptors.NoAsyncPhaseOverridden,
        DiagnosticDescriptors.AsyncPhaseNotWired,
        DiagnosticDescriptors.MissingPartialModifier,
        DiagnosticDescriptors.GenericCmdletType,
        DiagnosticDescriptors.InvalidAsyncPhaseSignature,
        DiagnosticDescriptors.NoValidAsyncPhaseDeclared,
        DiagnosticDescriptors.MarkerAttributeOnNonCmdletType,
        DiagnosticDescriptors.AsyncPhaseNotDeclared,
    ];

    /// <inheritdoc />
    public override void Initialize(
        AnalysisContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSymbolStartAction(AnalyzeTypeStart, SymbolKind.NamedType);

        // PSA1007〜PSA1012 はメソッド本体を見る必要が無い純粋なシンボル検査なので、TypeWiringFacts を組み立てる
        // AnalyzeTypeStart には混ぜず独立に登録する。AnalyzeTypeStart は Cmdlet / CmdletProvider 派生でない型を
        // 早期 return するが、PSA1011 はまさにその型を対象にするため、分離した方が早期 return の再編も要らない。
        context.RegisterSymbolAction(AnalyzeGeneratorTrigger, SymbolKind.NamedType);

        context.RegisterSyntaxNodeAction(AnalyzeConfigureAwait, SyntaxKind.InvocationExpression);
    }

    /// <summary>
    /// 型 1 件の解析を開始する。型内のすべての呼び出し式から観測した事実 (<see cref="TypeWiringFacts"/>) を集め、
    /// 型の解析完了時に停止処理の欠落 (PSA1001/1002/1003)・無駄な基底継承 (PSA1005)・死んだ非同期フェーズ (PSA1006) を報告する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>構文ノードではなくシンボル単位で登録する。</b> <c>partial</c> 型は宣言が複数のファイルに分かれ得るため、
    /// <c>RegisterSyntaxNodeAction(…, ClassDeclaration)</c> では宣言ごとにアクションが発火し、各宣言からは自分の
    /// 直下のメンバしか見えない。すると「別ファイルの <c>partial</c> に <c>StopProcessing</c> を正しく書いている」型で
    /// PSA1001 が誤発火し、逆に「<c>RunAsyncMethod</c> を呼ぶ宣言と <c>StopProcessing</c> の宣言が別ファイル」の型では
    /// PSA1002 を取りこぼす。同じ診断が宣言ごとに重複報告される問題も生じる。
    /// </para>
    /// <para>
    /// Generator 側 (<see cref="AsyncCmdletGenerator"/>) は <c>typeSymbol.GetMembers()</c> で全宣言のメンバを見るため、
    /// 構文単位のままでは Generator と Analyzer で型の見え方が食い違い、抑制条件 (<see cref="GeneratesStopProcessing"/>) も
    /// 噛み合わない。シンボル単位なら型ごとに一度だけ走り、メンバは宣言の分割に関わらず一様に見える。
    /// </para>
    /// <para>
    /// ただし <c>RegisterSymbolAction</c> ではメソッド本体 (呼び出し式) を見られない。本体を見るために
    /// <c>Compilation.GetSemanticModel</c> を呼ぶのは禁じ手 (RS1030: 解析対象外のツリーのモデルを作り直すため、
    /// キャッシュを無駄にし IDE の増分解析を壊す) なので、<see cref="AnalysisContext.RegisterSymbolStartAction"/> で
    /// 型のスコープを開き、その中に入れ子で登録した構文アクションに<b>与えられた</b>
    /// <see cref="SyntaxNodeAnalysisContext.SemanticModel"/> を使って事実を集め、
    /// <see cref="SymbolStartAnalysisContext.RegisterSymbolEndAction"/> で型ごとに一度だけ報告する。
    /// </para>
    /// </remarks>
    private static void AnalyzeTypeStart(
        SymbolStartAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol { TypeKind: TypeKind.Class } typeSymbol)
        {
            return;
        }

        var compilation = context.Compilation;

        var isCmdlet = CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.Cmdlet, typeSymbol);
        var isProvider = CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.CmdletProvider, typeSymbol);

        if (!isCmdlet && !isProvider)
        {
            return;
        }

        var facts = new TypeWiringFacts();

        context.RegisterSyntaxNodeAction(
            nodeContext => facts.Observe(nodeContext, typeSymbol),
            SyntaxKind.InvocationExpression);

        context.RegisterSymbolEndAction(
            endContext => ReportTypeDiagnostics(endContext, typeSymbol, isProvider, facts));
    }

    /// <summary>
    /// 型内のすべての呼び出し式を観測し終えた時点で、その型に対する診断を報告する。
    /// </summary>
    private static void ReportTypeDiagnostics(
        SymbolAnalysisContext context,
        INamedTypeSymbol typeSymbol,
        bool isProvider,
        TypeWiringFacts facts)
    {
        var compilation = context.Compilation;

        AnalyzeNoAsyncPhaseOverridden(context, typeSymbol);

        // PSA1006: [AsyncCmdlet] 型で、あるフェーズの *Async と手書き同期版が両方あり非同期側が呼ばれない。
        AnalyzeAsyncPhaseNotWired(context, typeSymbol, facts);

        // RunAsyncMethod を型内で呼んでいなければ、この型は PSAsync2 を使っておらず停止処理の検査対象外。
        if (!facts.UsesRunAsyncMethod)
        {
            return;
        }

        var stopProcessing = FindStopProcessingOverride(typeSymbol);

        if (isProvider)
        {
            // CmdletProvider には PipelineStopToken が無く、エンジンによる自動吸収も無い。
            // よって StopProcessing のオーバーライドはすべての環境で必須になる。
            if (stopProcessing is null &&
                !GeneratesStopProcessing(compilation, typeSymbol, WellKnownTypeNames.AsyncCmdletProviderAttribute))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.ProviderStopProcessingRequired,
                    GetTypeReportLocation(typeSymbol)));
            }

            return;
        }

        // ここから Cmdlet の検査。基底クラス (AsyncCmdlet / AsyncPSCmdlet) を継承していれば、
        // 停止処理は基底クラスが肩代わりするので何も報告しない。
        if (InheritsAsyncBaseClass(typeSymbol, compilation))
        {
            return;
        }

        // 層 1 (PS 7.6+) が使える環境では PipelineStopToken が自動吸収されるため StopProcessing は不要。
        if (CmdletSymbols.HasPipelineStopToken(compilation))
        {
            return;
        }

        if (stopProcessing is null)
        {
            // Generator が StopProcessing を生成する型 ([AsyncCmdlet] 付き partial で手書き StopProcessing 無し) なら、
            // 手書き断片には現れなくてもオーバーライドは生成されるので PSA1001 は出さない (Generator との二重発火を防ぐ)。
            if (GeneratesStopProcessing(compilation, typeSymbol, WellKnownTypeNames.AsyncCmdletAttribute))
            {
                return;
            }

            // PSA1001: 旧環境で RunAsyncMethod を使うのに StopProcessing のオーバーライドが無い。
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.StopProcessingNotWired,
                GetTypeReportLocation(typeSymbol)));

            return;
        }

        // PSA1002: StopProcessing はあるが本体で StopAsyncMethods(this) を呼んでいない。
        if (!facts.CallsStopAsyncMethods(stopProcessing))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.StopAsyncMethodsNotCalled,
                stopProcessing.Locations[0]));
        }
    }

    /// <summary>
    /// 型に対する診断の報告位置を返す。<c>partial</c> 型は宣言が複数あり得るので、宣言順で最初のものを選ぶ。
    /// </summary>
    /// <remarks>
    /// <see cref="ISymbol.Locations"/> は宣言の識別子の位置を指すため、構文単位で解析していたときの
    /// <c>classDeclaration.Identifier.GetLocation()</c> と同じ位置になる (報告位置に依存する CodeFix
    /// <c>StopProcessingCodeFixProvider</c> は識別子から <c>ClassDeclarationSyntax</c> を辿るので互換)。
    /// 位置の選択を宣言順に固定することで、コンパイル間で報告位置が揺れないようにする。
    /// </remarks>
    private static Location GetTypeReportLocation(
        INamedTypeSymbol typeSymbol)
    {
        return typeSymbol.Locations[0];
    }

    /// <summary>
    /// PSA1005: <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を直接継承しているのに、非同期メソッドを 1 つもオーバーライドしていない型を報告する。
    /// </summary>
    private static void AnalyzeNoAsyncPhaseOverridden(
        SymbolAnalysisContext context,
        INamedTypeSymbol typeSymbol)
    {
        var baseType = typeSymbol.BaseType;

        var inheritsAsyncBase =
            CmdletSymbols.MatchesAnyWellKnownType(context.Compilation, WellKnownTypeNames.AsyncCmdlet, baseType) ||
            CmdletSymbols.MatchesAnyWellKnownType(context.Compilation, WellKnownTypeNames.AsyncPSCmdlet, baseType);

        if (!inheritsAsyncBase)
        {
            return;
        }

        var overridesAnyAsyncPhase = typeSymbol
            .GetMembers()
            .OfType<IMethodSymbol>()
            .Any(static m => m.IsOverride && m.Name is
                WellKnownTypeNames.BeginProcessingAsync or
                WellKnownTypeNames.ProcessRecordAsync or
                WellKnownTypeNames.EndProcessingAsync);

        if (overridesAnyAsyncPhase)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.NoAsyncPhaseOverridden,
            GetTypeReportLocation(typeSymbol)));
    }

    /// <summary>
    /// PSA1006: <c>[AsyncCmdlet]</c> を付けた型で、あるフェーズについて <c>{Phase}Async</c> と手書きの同期 <c>{Phase}()</c> の
    /// 両方が宣言されており (Source Generator は同期側を生成できない)、かつ手書き同期側が
    /// <c>RunAsyncMethod(this.{Phase}Async)</c> を呼んでいないため <c>{Phase}Async</c> が死んでいる型を報告する。
    /// </summary>
    private static void AnalyzeAsyncPhaseNotWired(
        SymbolAnalysisContext context,
        INamedTypeSymbol typeSymbol,
        TypeWiringFacts facts)
    {
        // Generator の起動条件と揃える: [AsyncCmdlet] が付いていなければ生成が起きず、この診断の前提も成り立たない。
        if (!HasAttribute(context.Compilation, typeSymbol, WellKnownTypeNames.AsyncCmdletAttribute))
        {
            return;
        }

        CheckPhase(context, typeSymbol, facts, WellKnownTypeNames.ProcessRecordAsync, WellKnownTypeNames.ProcessRecord);
        CheckPhase(context, typeSymbol, facts, WellKnownTypeNames.BeginProcessingAsync, WellKnownTypeNames.BeginProcessing);
        CheckPhase(context, typeSymbol, facts, WellKnownTypeNames.EndProcessingAsync, WellKnownTypeNames.EndProcessing);

        static void CheckPhase(
            SymbolAnalysisContext context,
            INamedTypeSymbol typeSymbol,
            TypeWiringFacts facts,
            string asyncMethodName,
            string syncMethodName)
        {
            // {Phase}Async (CancellationToken を 1 つ受け PSTask を返す) が宣言されていなければ対象外。
            if (!DeclaresAsyncPhase(typeSymbol, asyncMethodName, context.Compilation))
            {
                return;
            }

            // 手書きの同期 {Phase}() が無ければ Generator がオーバーライドを生成するので死なない (対象外)。
            var syncMethod = FindSyncPhaseOverride(typeSymbol, syncMethodName);
            if (syncMethod is null)
            {
                return;
            }

            // 手書き同期側が RunAsyncMethod(this.{Phase}Async) を呼んでいれば非同期側は実行される (対象外)。
            if (facts.WiresAsyncPhase(syncMethod, asyncMethodName))
            {
                return;
            }

            // ここまで来たら {Phase}Async は死んでいる。手書き同期側の識別子位置に報告する。
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.AsyncPhaseNotWired,
                syncMethod.Locations[0],
                asyncMethodName,
                syncMethodName));
        }
    }

    /// <summary>
    /// PSA1007〜PSA1012: マーカー属性を付けた型について、<see cref="AsyncCmdletGenerator"/> が黙って生成を
    /// スキップする条件を検査し、理由別に報告する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Generator は生成条件を満たさない型に対して <c>return null</c> するだけで利用者には何も伝わらないため、
    /// 「<c>[AsyncCmdlet]</c> を付けたのに何も生成されず、警告もエラーも出ないまま cmdlet が黙って何もしない」
    /// 状態が出荷され得る。ここではその条件を Generator と同じ判定で再現し、理由ごとに診断へ変換する。
    /// </para>
    /// <para>
    /// <b>検査はマーカー属性が付いている型に閉じる。</b> 属性を付けた時点で「Generator に生成させる」意図が
    /// 表明されているので、利用者の意図を推測せずに「表明された意図と実際の挙動の食い違い」だけを指摘できる。
    /// 属性なしで <c>{Phase}Async</c> を書いている型 (3 流儀のどれを選ぼうとしていたかが判らない) には干渉しない。
    /// </para>
    /// <para>
    /// <b>複数の理由が同時に成立したら全部報告する</b> (例: 非 <c>partial</c> かつ有効フェーズ皆無 → PSA1007 と
    /// PSA1010 の両方)。それぞれ別個に直す必要がある独立した欠陥なので、片方に丸めない。
    /// </para>
    /// </remarks>
    private static void AnalyzeGeneratorTrigger(
        SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol typeSymbol)
        {
            return;
        }

        var compilation = context.Compilation;

        var cmdletAttribute = FindAttribute(compilation, typeSymbol, WellKnownTypeNames.AsyncCmdletAttribute);
        var providerAttribute = FindAttribute(compilation, typeSymbol, WellKnownTypeNames.AsyncCmdletProviderAttribute);

        if (cmdletAttribute is null && providerAttribute is null)
        {
            return;
        }

        // PSA1011: 属性が要求する基底型を継承していなければ、生成の前提が崩れているのでこの属性はここで打ち切る。
        var cmdletMarkerApplies = cmdletAttribute is not null &&
            CheckMarkerAttributeTarget(context, typeSymbol, cmdletAttribute, WellKnownTypeNames.Cmdlet, "Cmdlet");

        var providerMarkerApplies = providerAttribute is not null &&
            CheckMarkerAttributeTarget(context, typeSymbol, providerAttribute, WellKnownTypeNames.CmdletProvider, "CmdletProvider");

        if (!cmdletMarkerApplies && !providerMarkerApplies)
        {
            return;
        }

        // PSA1007 / PSA1008: 生成物を追記できる形か (CanGenerateFor と同じ走査)。cmdlet とプロバイダーの両方に効く。
        AnalyzeGenerationCapability(context, typeSymbol);

        if (!cmdletMarkerApplies)
        {
            // プロバイダーはフェーズフックの呼び出しを生成せず (呼び出し位置もシグネチャも一様でない)、
            // {Phase}Async に相当する規約が存在しないので、以降のフェーズ検査は行わない。
            return;
        }

        AnalyzeAsyncPhaseDeclarations(context, typeSymbol, cmdletAttribute!);
    }

    /// <summary>
    /// PSA1011: マーカー属性が要求する基底型を継承しているかを検査する。継承していれば <c>true</c> を返し、
    /// していなければ属性の位置に報告して <c>false</c> を返す。
    /// </summary>
    private static bool CheckMarkerAttributeTarget(
        SymbolAnalysisContext context,
        INamedTypeSymbol typeSymbol,
        AttributeData attribute,
        string requiredBaseTypeMetadataName,
        string requiredBaseTypeDisplayName)
    {
        if (CmdletSymbols.InheritsFromOrEquals(context.Compilation, requiredBaseTypeMetadataName, typeSymbol))
        {
            return true;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.MarkerAttributeOnNonCmdletType,
            GetAttributeReportLocation(typeSymbol, attribute),
            attribute.AttributeClass?.Name ?? string.Empty,
            requiredBaseTypeDisplayName));

        return false;
    }

    /// <summary>
    /// PSA1007 / PSA1008: 生成物を追記できる形かを、対象の型から外側へ遡って検査する
    /// (<see cref="AsyncCmdletGenerator"/> の <c>CanGenerateFor</c> と同じ走査)。
    /// </summary>
    /// <remarks>
    /// <b>PSA1007 は <c>partial</c> を欠く段ごとに 1 件ずつ独立に報告する</b> — 入れ子で外側も内側も
    /// 非 <c>partial</c> なら 2 件出る。CodeFix (<c>MakePartialCodeFixProvider</c>) が 1 件 1 宣言で完結し、
    /// FixAll での編集が同じ宣言に重ならないための前提になっている。
    /// </remarks>
    private static void AnalyzeGenerationCapability(
        SymbolAnalysisContext context,
        INamedTypeSymbol typeSymbol)
    {
        for (var current = typeSymbol; current is not null; current = current.ContainingType)
        {
            if (!CmdletSymbols.IsPartial(current))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.MissingPartialModifier,
                    GetTypeReportLocation(current),
                    current.Name));
            }

            if (!current.TypeParameters.IsEmpty)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.GenericCmdletType,
                    GetTypeReportLocation(current),
                    current.Name));
            }
        }
    }

    /// <summary>
    /// PSA1009 / PSA1010 / PSA1012: <c>[AsyncCmdlet]</c> 型の非同期フェーズの宣言状況を検査する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>{Phase}Async</c> という名前は <c>[AsyncCmdlet]</c> 型において予約されている。</b> 属性を付けた型では
    /// <c>BeginProcessingAsync</c> / <c>ProcessRecordAsync</c> / <c>EndProcessingAsync</c> の 3 つの名前は PSAsync2 の
    /// 規約領域であり、<c>PSTask {Phase}Async(CancellationToken)</c> 以外の形を許さない。別用途で使いたければ
    /// 名前を変える (予約語との衝突なので回避手段が機械的に定まる)。
    /// </para>
    /// <para>
    /// この方針から、フェーズごとの判定は<b>名前を使っているかどうか</b>で PSA1009 と PSA1012 に排他に分かれる。
    /// 名前があれば「シグネチャを正せ」(PSA1009)、無ければ「雛形を足すか？」(PSA1012) の担当で、両方が同じ
    /// フェーズに出ることはない。これにより PSA1012 の CodeFix を適用して CS0111 (重複定義) になる経路が
    /// 構造的に存在しなくなる。同期フェーズを手書きしていても PSA1009 は報告する (逃げ道は設けない)。
    /// </para>
    /// <para>
    /// 一方 PSA1010 は<b>型単位</b>で「この属性が何も生成していない」を言う規則なので、名前の有無ではなく
    /// 有効な宣言の存在で判定する。よって <c>Task ProcessRecordAsync(ct)</c> だけがある型では PSA1009 (メソッド位置:
    /// シグネチャを正す) と PSA1010 (属性位置: 属性を外す) の両方が出る。直し方が別なので、どちらかに丸めない。
    /// </para>
    /// </remarks>
    private static void AnalyzeAsyncPhaseDeclarations(
        SymbolAnalysisContext context,
        INamedTypeSymbol typeSymbol,
        AttributeData attribute)
    {
        var anyValidPhase = false;

        anyValidPhase |= CheckPhase(context, typeSymbol, WellKnownTypeNames.BeginProcessingAsync, WellKnownTypeNames.BeginProcessing);
        anyValidPhase |= CheckPhase(context, typeSymbol, WellKnownTypeNames.ProcessRecordAsync, WellKnownTypeNames.ProcessRecord);
        anyValidPhase |= CheckPhase(context, typeSymbol, WellKnownTypeNames.EndProcessingAsync, WellKnownTypeNames.EndProcessing);

        if (anyValidPhase)
        {
            return;
        }

        // PSA1010: 有効な {Phase}Async が 1 つも無い = この属性は何も生成していない。
        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.NoValidAsyncPhaseDeclared,
            GetAttributeReportLocation(typeSymbol, attribute)));

        static bool CheckPhase(
            SymbolAnalysisContext context,
            INamedTypeSymbol typeSymbol,
            string asyncMethodName,
            string syncMethodName)
        {
            var methods = typeSymbol
                .GetMembers(asyncMethodName)
                .OfType<IMethodSymbol>()
                .ToImmutableArray();

            if (methods.IsEmpty)
            {
                // 名前が使われていないフェーズ。同期側を手書きしていれば「このフェーズは非同期にしない」意図の
                // 表明なので何も言わない (Generator もこのフェーズは生成しない)。
                if (!DeclaresParameterlessMethod(typeSymbol, syncMethodName))
                {
                    // PSA1012 (Hidden): 雛形を追加する CodeFix を電球に出すためだけの診断。
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.AsyncPhaseNotDeclared,
                        GetTypeReportLocation(typeSymbol),
                        ImmutableDictionary<string, string?>.Empty.Add(AsyncMethodNameProperty, asyncMethodName),
                        asyncMethodName,
                        syncMethodName));
                }

                return false;
            }

            if (methods.Any(method => IsRecognizedAsyncPhaseMethod(method, context.Compilation)))
            {
                return true;
            }

            // PSA1009: 名前は予約されているのに、認識されるシグネチャのオーバーロードが 1 つも無い。
            foreach (var method in methods)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.InvalidAsyncPhaseSignature,
                    method.Locations[0],
                    asyncMethodName));
            }

            return false;
        }
    }

    /// <summary>
    /// <paramref name="method"/> が <see cref="AsyncCmdletGenerator"/> が認識する非同期フェーズの形
    /// (<c>CancellationToken</c> を 1 つ受け <c>PSTask</c> を返す) かを判定する。
    /// </summary>
    private static bool IsRecognizedAsyncPhaseMethod(
        IMethodSymbol method,
        Compilation compilation)
    {
        return method.Parameters.Length == 1
            && CmdletSymbols.IsCancellationTokenType(method.Parameters[0].Type, compilation)
            && CmdletSymbols.IsPSTaskVoidType(method.ReturnType, compilation);
    }

    /// <summary>
    /// この型が <paramref name="methodName"/> という名前の引数無しメソッドを自分で宣言しているかを判定する
    /// (<see cref="AsyncCmdletGenerator"/> の同期メンバ判定と同じ条件)。
    /// </summary>
    private static bool DeclaresParameterlessMethod(
        INamedTypeSymbol typeSymbol,
        string methodName)
    {
        return typeSymbol
            .GetMembers(methodName)
            .OfType<IMethodSymbol>()
            .Any(static method => method.Parameters.IsEmpty);
    }

    /// <summary>
    /// 属性そのものを指す報告位置を返す。
    /// </summary>
    /// <remarks>
    /// <see cref="AttributeData.ApplicationSyntaxReference"/> から位置を作るので、
    /// <c>using AC = PSAsync2.AsyncCmdletAttribute;</c> のようなエイリアス経由で書かれていても、名前の照合に頼らず
    /// 正しい <c>AttributeSyntax</c> に到達できる (属性を消す CodeFix がこの位置を使う)。宣言構文を持たない
    /// (メタデータ由来などの) 場合だけ型の位置へフォールバックする。
    /// </remarks>
    private static Location GetAttributeReportLocation(
        INamedTypeSymbol typeSymbol,
        AttributeData attribute)
    {
        return attribute.ApplicationSyntaxReference is { } reference
            ? Location.Create(reference.SyntaxTree, reference.Span)
            : GetTypeReportLocation(typeSymbol);
    }

    /// <summary>
    /// PSA1004: <c>PSTask</c> を返す async 関数内の await に付いた冗長な <c>ConfigureAwait</c> の呼び出しを報告する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 「冗長」なのは、継続の再開先や文脈キャプチャに影響するオプションだけである。<c>PSTaskMethodBuilder</c> が
    /// awaiter を問わず継続をポンプへ Post するため、それらは no-op になる。一方、awaiter 自身の
    /// <c>IsCompleted</c> / <c>GetResult</c> の挙動を変えるオプションはポンプの外側で効くので冗長ではない。
    /// </para>
    /// <list type="bullet">
    /// <item><c>ConfigureAwait(bool)</c>: 継続先の指定のみ。常に冗長。</item>
    /// <item><c>ConfigureAwait(ConfigureAwaitOptions)</c>: <c>None</c> / <c>ContinueOnCapturedContext</c> だけなら冗長。
    /// <c>SuppressThrowing</c> (例外の再スロー抑止) や <c>ForceYielding</c> (常に継続経路を通す) のビットを含むなら
    /// 効果があるので報告しない。定数畳み込みできない引数も、安全側に倒して報告しない。</item>
    /// </list>
    /// </remarks>
    private static void AnalyzeConfigureAwait(
        SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess ||
            memberAccess.Name.Identifier.ValueText != WellKnownTypeNames.ConfigureAwait)
        {
            return;
        }

        // この ConfigureAwait 呼び出しが await のオペランド内にあることを確認する
        // (単に ConfigureAwait を呼ぶだけで await しないケースは対象外)。
        if (invocation.FirstAncestorOrSelf<AwaitExpressionSyntax>() is null)
        {
            return;
        }

        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol { Name: WellKnownTypeNames.ConfigureAwait } method)
        {
            return;
        }

        if (!IsRedundantConfigureAwaitCall(method, invocation, context.SemanticModel, context.Compilation, context.CancellationToken))
        {
            return;
        }

        if (!AsyncFunctionContext.IsInPSTaskReturningFunction(invocation, context.SemanticModel, context.Compilation, context.CancellationToken))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.RedundantConfigureAwait,
            memberAccess.Name.GetLocation()));
    }

    /// <summary>
    /// <paramref name="method"/> が <c>ConfigureAwait</c> のうち PSTask 文脈で確実に no-op になるものかを判定する。
    /// </summary>
    /// <remarks>
    /// 対象は BCL の <c>Task</c> / <c>ValueTask</c> 系に宣言された <c>ConfigureAwait</c> に限る。同名メソッドは利用者が
    /// 自作の awaitable にも定義でき、そちらの意味論は判らないので冗長と決めつけられない。
    /// <c>bool</c> オーバーロードは継続先の指定でしかないので常に no-op。<c>ConfigureAwaitOptions</c> オーバーロードは、
    /// 引数が定数畳み込みでき、かつ「継続先の指定」に相当する冗長なビット (<c>None</c> そのもの、または
    /// <c>ContinueOnCapturedContext</c>) を含むときに冗長とみなす。<c>SuppressThrowing</c> / <c>ForceYielding</c> と
    /// 併記されていても、<c>ContinueOnCapturedContext</c> のビット自体は無意味なので報告する。
    /// </remarks>
    private static bool IsRedundantConfigureAwaitCall(
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (method.Parameters.Length != 1)
        {
            return false;
        }

        // 自作 awaitable の ConfigureAwait を巻き込まないよう、宣言型を BCL の Task / ValueTask 系に限定する。
        if (!CmdletSymbols.IsBclTaskLikeType((method.ReducedFrom ?? method).ContainingType, compilation))
        {
            return false;
        }

        var parameterType = method.Parameters[0].Type;

        if (parameterType.SpecialType == SpecialType.System_Boolean)
        {
            return true;
        }

        if (!CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.ConfigureAwaitOptions, parameterType))
        {
            return false;
        }

        var arguments = invocation.ArgumentList.Arguments;
        if (arguments.Count != 1)
        {
            return false;
        }

        var constant = semanticModel.GetConstantValue(arguments[0].Expression, cancellationToken);

        // 定数畳み込みできない (実行時に決まる) 引数は、無意味なビットが立っているか判断できないので報告しない。
        if (!constant.HasValue || constant.Value is not int options)
        {
            return false;
        }

        // ConfigureAwaitOptions: None=0, ContinueOnCapturedContext=1, SuppressThrowing=2, ForceYielding=4。
        // 継続先を指定する ContinueOnCapturedContext ビットは PSTask 文脈で no-op。None (0) 単独も同様に無意味。
        // SuppressThrowing / ForceYielding と併記されていても ContinueOnCapturedContext ビット自体は冗長なので報告する。
        const int ContinueOnCapturedContext = 0b001;

        return options == 0 || (options & ContinueOnCapturedContext) != 0;
    }

    /// <summary>
    /// この型に対して Source Generator が <c>StopProcessing</c> のオーバーライドを生成するかを、Generator の起動条件を
    /// 再現して判定する。生成される場合、それは手書き断片には現れず別ファイル (*.g.cs) に出るため、
    /// 停止処理の欠落診断 (PSA1001 / PSA1003) を出すと Generator と二重発火してしまう。それを抑制する用途に使う。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Generator (<see cref="AsyncCmdletGenerator"/>) が <c>StopProcessing</c> を生成する条件は「マーカー属性付き
    /// ∧ <c>partial</c> ∧ 手書き <c>StopProcessing</c> オーバーライド無し」。手書きがある場合は Generator も生成を
    /// スキップし、その手書きは PSA1002 (<c>StopAsyncMethods</c> 未呼び出し) の通常検査に乗るので、ここでは
    /// <c>stopProcessing is null</c> の呼び出し側と合わせて「手書きが無い」ケースだけを抑制対象にする。
    /// </para>
    /// <para>
    /// <c>partial</c> 修飾子はすべての宣言に必要なので、どの宣言を見ても結果は同じだが、シンボルからは
    /// 宣言構文を辿って判定する必要がある。<c>partial</c> はキーワードであり <c>using</c> エイリアスの影響を
    /// 受けないため、構文で判定して差し支えない (型名の判定と違い canonical name を引く必要が無い)。
    /// </para>
    /// </remarks>
    private static bool GeneratesStopProcessing(
        Compilation compilation,
        INamedTypeSymbol typeSymbol,
        string attributeMetadataName)
    {
        return CmdletSymbols.IsPartial(typeSymbol)
            && HasAttribute(compilation, typeSymbol, attributeMetadataName);
    }

    /// <summary>
    /// この型に、<paramref name="attributeMetadataName"/> のメタデータ名を持つ属性が付いているかを判定する。
    /// </summary>
    private static bool HasAttribute(
        Compilation compilation,
        INamedTypeSymbol typeSymbol,
        string attributeMetadataName)
    {
        return FindAttribute(compilation, typeSymbol, attributeMetadataName) is not null;
    }

    /// <summary>
    /// この型に付いた、<paramref name="attributeMetadataName"/> のメタデータ名を持つ属性の
    /// <see cref="AttributeData"/> を返す。付いていなければ <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 属性そのものの位置に報告する診断 (PSA1010 / PSA1011) は、<see cref="AttributeData"/> から
    /// <see cref="AttributeData.ApplicationSyntaxReference"/> を辿って位置を得るため、
    /// 有無の真偽値では足りずデータ本体が必要になる。
    /// </remarks>
    private static AttributeData? FindAttribute(
        Compilation compilation,
        INamedTypeSymbol typeSymbol,
        string attributeMetadataName)
    {
        foreach (var attribute in typeSymbol.GetAttributes())
        {
            if (CmdletSymbols.MatchesAnyWellKnownType(compilation, attributeMetadataName, attribute.AttributeClass))
            {
                return attribute;
            }
        }

        return null;
    }

    /// <summary>
    /// この型が <paramref name="asyncMethodName"/> という名前の、<see cref="AsyncCmdletGenerator"/> のトリガ条件を
    /// 満たすメソッド (<c>CancellationToken</c> を 1 つ受け取り <c>PSTask</c> を返す) を宣言しているかを判定する。
    /// </summary>
    private static bool DeclaresAsyncPhase(
        INamedTypeSymbol typeSymbol,
        string asyncMethodName,
        Compilation compilation)
    {
        return typeSymbol
            .GetMembers(asyncMethodName)
            .OfType<IMethodSymbol>()
            .Any(method => IsRecognizedAsyncPhaseMethod(method, compilation));
    }

    /// <summary>
    /// この型が <paramref name="syncMethodName"/> という名前の (引数無しの) 同期フェーズをオーバーライドしていれば、
    /// そのメソッドシンボルを返す。無ければ <c>null</c>。
    /// </summary>
    private static IMethodSymbol? FindSyncPhaseOverride(
        INamedTypeSymbol typeSymbol,
        string syncMethodName)
    {
        return typeSymbol
            .GetMembers(syncMethodName)
            .OfType<IMethodSymbol>()
            .FirstOrDefault(static method => method is { IsOverride: true, Parameters.IsEmpty: true });
    }

    /// <summary>
    /// この型が <c>StopProcessing</c> をオーバーライドしていれば、そのメソッドシンボルを返す。無ければ <c>null</c>。
    /// </summary>
    /// <remarks>
    /// <c>partial</c> の分割に関わらず型のメンバ全体から探すため
    /// <see cref="INamespaceOrTypeSymbol.GetMembers(string)"/> を使う。
    /// </remarks>
    private static IMethodSymbol? FindStopProcessingOverride(
        INamedTypeSymbol typeSymbol)
    {
        return typeSymbol
            .GetMembers(WellKnownTypeNames.StopProcessing)
            .OfType<IMethodSymbol>()
            .FirstOrDefault(static method => method.IsOverride);
    }

    /// <summary>
    /// この型が <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を継承しているかを判定する。継承していれば停止処理は基底が肩代わりする。
    /// </summary>
    private static bool InheritsAsyncBaseClass(
        INamedTypeSymbol typeSymbol,
        Compilation compilation)
    {
        return CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.AsyncCmdlet, typeSymbol)
            || CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.AsyncPSCmdlet, typeSymbol);
    }

    /// <summary>
    /// 型 1 件について、その型のすべての宣言 (<c>partial</c> なら複数ファイル) にまたがって観測した事実を集約する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 停止処理とフェーズの呼び出しの判定には呼び出し式 (メソッド本体) を見る必要があるが、シンボルのアクションからは本体が
    /// 見えず、<c>Compilation.GetSemanticModel</c> を呼ぶのは禁じ手 (RS1030)。そこで
    /// <see cref="AnalysisContext.RegisterSymbolStartAction"/> のスコープ内に登録した構文アクションで呼び出しを 1 つずつ
    /// 観測し、必要な事実だけをこのオブジェクトへ蓄積する。構文アクションには適切な
    /// <see cref="SyntaxNodeAnalysisContext.SemanticModel"/> が与えられるため、シンボル解決も安全に行える。
    /// </para>
    /// <para>
    /// <see cref="AnalysisContext.EnableConcurrentExecution"/> しているので、同一型の複数宣言に対する観測が並行しうる。
    /// 蓄積先はスレッドセーフなコレクションにし、報告は
    /// <see cref="SymbolStartAnalysisContext.RegisterSymbolEndAction"/> (全観測の完了後に一度だけ呼ばれる) で行う。
    /// </para>
    /// </remarks>
    private sealed class TypeWiringFacts
    {
        /// <summary><c>StopAsyncMethods</c> を本体で呼んでいるメソッドの集合。</summary>
        private readonly ConcurrentDictionary<ISymbol, bool> _stopAsyncMethodsCallers =
            new(SymbolEqualityComparer.Default);

        /// <summary>メソッドごとに、<c>RunAsyncMethod</c> 経由で呼び出している <c>{Phase}Async</c> の名前の集合。</summary>
        private readonly ConcurrentDictionary<ISymbol, ConcurrentDictionary<string, bool>> _wiredAsyncPhases =
            new(SymbolEqualityComparer.Default);

        private volatile bool _usesRunAsyncMethod;

        /// <summary>
        /// この型のどこかで <c>RunAsyncMethod</c> を呼んでいるか (= この型が PSAsync2 を使っているか)。
        /// </summary>
        public bool UsesRunAsyncMethod => this._usesRunAsyncMethod;

        /// <summary>
        /// 呼び出し式 1 つを観測し、PSAsync2 の利用に関係するものだけを記録する。
        /// </summary>
        public void Observe(
            SyntaxNodeAnalysisContext context,
            INamedTypeSymbol typeSymbol)
        {
            var invocation = (InvocationExpressionSyntax)context.Node;
            var semanticModel = context.SemanticModel;
            var cancellationToken = context.CancellationToken;
            var compilation = context.Compilation;

            if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
            {
                return;
            }

            var isRunAsyncMethod = method.Name == WellKnownTypeNames.RunAsyncMethod;
            var isStopAsyncMethods = method.Name == WellKnownTypeNames.StopAsyncMethods;

            if (!isRunAsyncMethod && !isStopAsyncMethods)
            {
                return;
            }

            if (!IsPSAsync2RunnerMethod(method, compilation))
            {
                return;
            }

            // 入れ子の型は自分の SymbolStart スコープで別途解析されるため、外側の型の事実に混ぜない。
            var enclosingMethod = GetEnclosingMethod(context.ContainingSymbol);

            if (enclosingMethod is not null &&
                !SymbolEqualityComparer.Default.Equals(enclosingMethod.ContainingType, typeSymbol))
            {
                return;
            }

            if (isStopAsyncMethods)
            {
                if (enclosingMethod is not null)
                {
                    this._stopAsyncMethodsCallers[enclosingMethod] = true;
                }

                return;
            }

            this._usesRunAsyncMethod = true;

            if (enclosingMethod is null)
            {
                return;
            }

            // 引数に渡されたメソッドグループ / ラムダが指す {Phase}Async の名前を、呼び出し元メソッドごとに覚えておく。
            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                foreach (var name in EnumerateReferencedMethodNames(argument.Expression, semanticModel, cancellationToken))
                {
                    this._wiredAsyncPhases
                        .GetOrAdd(enclosingMethod, static _ => new ConcurrentDictionary<string, bool>(StringComparer.Ordinal))
                        [name] = true;
                }
            }
        }

        /// <summary>
        /// <paramref name="method"/> の本体で <c>StopAsyncMethods(this)</c> を呼んでいるかを返す (PSA1002)。
        /// </summary>
        public bool CallsStopAsyncMethods(
            IMethodSymbol method)
        {
            return this._stopAsyncMethodsCallers.ContainsKey(method);
        }

        /// <summary>
        /// <paramref name="syncMethod"/> の本体で <c>RunAsyncMethod(this.{asyncMethodName})</c> を呼んでいるかを返す (PSA1006)。
        /// </summary>
        public bool WiresAsyncPhase(
            IMethodSymbol syncMethod,
            string asyncMethodName)
        {
            return this._wiredAsyncPhases.TryGetValue(syncMethod, out var names)
                && names.ContainsKey(asyncMethodName);
        }

        /// <summary>
        /// <paramref name="method"/> が PSAsync2 の <c>AsyncMethodRunner</c> / <c>CmdletExtensions</c> に宣言された
        /// メソッドかを判定する。糖衣拡張メソッドとして呼ばれている場合は縮退前の宣言型を見る。
        /// </summary>
        private static bool IsPSAsync2RunnerMethod(
            IMethodSymbol method,
            Compilation compilation)
        {
            var declaringType = (method.ReducedFrom ?? method).ContainingType;

            return CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.AsyncMethodRunner, declaringType)
                || CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.CmdletExtensions, declaringType);
        }

        /// <summary>
        /// 観測中のノードを囲む、名前を持つメソッド (ラムダ・ローカル関数の中なら、それらを囲む本来のメソッド) を返す。
        /// </summary>
        /// <remarks>
        /// <c>StopProcessing</c> や同期フェーズの本体に <c>() =&gt; …</c> のラムダ越しに書かれた呼び出しも
        /// 「そのメソッドが呼んでいる」と数えたいので、匿名関数・ローカル関数は透過して外側へ辿る。
        /// </remarks>
        private static IMethodSymbol? GetEnclosingMethod(
            ISymbol? containingSymbol)
        {
            for (var symbol = containingSymbol; symbol is not null; symbol = symbol.ContainingSymbol)
            {
                if (symbol is IMethodSymbol
                    {
                        MethodKind: not (MethodKind.AnonymousFunction or MethodKind.LocalFunction),
                    } method)
                {
                    return method;
                }
            }

            return null;
        }

        /// <summary>
        /// <paramref name="expression"/> が指すメソッド (メソッドグループ) の名前を列挙する。
        /// <c>this.ProcessRecordAsync</c> のような参照と、<c>ct =&gt; this.ProcessRecordAsync(ct)</c> のような
        /// ラムダの本体の呼び出しの両方を、シンボル解決で拾う。
        /// </summary>
        private static System.Collections.Generic.IEnumerable<string> EnumerateReferencedMethodNames(
            ExpressionSyntax expression,
            SemanticModel semanticModel,
            CancellationToken cancellationToken)
        {
            // メソッドグループ (this.ProcessRecordAsync) は GetSymbolInfo が候補として返す。
            var symbolInfo = semanticModel.GetSymbolInfo(expression, cancellationToken);

            if (symbolInfo.Symbol is IMethodSymbol symbol)
            {
                yield return symbol.Name;
            }

            foreach (var candidate in symbolInfo.CandidateSymbols)
            {
                if (candidate is IMethodSymbol candidateMethod)
                {
                    yield return candidateMethod.Name;
                }
            }

            // ラムダ (ct => this.ProcessRecordAsync(ct)) の場合は本体の呼び出しを辿る。
            foreach (var invocation in expression.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol invoked)
                {
                    yield return invoked.Name;
                }
            }
        }
    }
}
