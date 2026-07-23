using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PSAsync2.Analyzers;

/// <summary>
/// PSAsync2 を使う <c>Cmdlet</c> / <c>CmdletProvider</c> の停止 (<c>StopProcessing</c>) 配線の欠落と、
/// <c>PSTask</c> 文脈での冗長な <c>ConfigureAwait</c> を検出する <see cref="DiagnosticAnalyzer"/>。
/// </summary>
/// <remarks>
/// <para>
/// 検出する診断 (設計文書 §9.4)。層 1 (PS 7.6+ で <c>PipelineStopToken</c> が自動吸収される環境) が使えるかは
/// TargetFramework 文字列ではなく <c>Cmdlet.PipelineStopToken</c> の実在という<b>メタデータの機能検出</b>で判定する。
/// </para>
/// <list type="bullet">
/// <item><b>PSA1001</b>: 旧環境で <c>RunAsyncMethod(this, …)</c> を使う <c>Cmdlet</c> が <c>StopProcessing</c> を配線していない。</item>
/// <item><b>PSA1002</b>: <c>StopProcessing</c> をオーバーライドしているが本体で <c>StopAsyncMethods(this)</c> を呼んでいない。</item>
/// <item><b>PSA1003</b>: <c>RunAsyncMethod(this, …)</c> を使う <c>CmdletProvider</c> が <c>StopProcessing</c> をオーバーライドしていない (全環境で必須)。</item>
/// <item><b>PSA1004</b>: <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返す async 関数内の await に冗長な <c>ConfigureAwait</c> を付けている。</item>
/// <item><b>PSA1005</b>: <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を継承しているのに <c>*Async</c> メソッドを 1 つもオーバーライドしていない。</item>
/// <item><b>PSA1006</b>: <c>[AsyncCmdlet]</c> 型で、あるフェーズの <c>{Phase}Async</c> と手書き同期 <c>{Phase}()</c> が両方あり、同期側が <c>RunAsyncMethod</c> を呼ばず <c>{Phase}Async</c> が死んでいる。</item>
/// </list>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AsyncCmdletAnalyzer :
    DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        DiagnosticDescriptors.StopProcessingNotWired,
        DiagnosticDescriptors.StopAsyncMethodsNotCalled,
        DiagnosticDescriptors.ProviderStopProcessingRequired,
        DiagnosticDescriptors.RedundantConfigureAwait,
        DiagnosticDescriptors.NoAsyncPhaseOverridden,
        DiagnosticDescriptors.AsyncPhaseNotWired,
    ];

    /// <inheritdoc />
    public override void Initialize(
        AnalysisContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeClassDeclaration, SyntaxKind.ClassDeclaration);
        context.RegisterSyntaxNodeAction(AnalyzeConfigureAwait, SyntaxKind.InvocationExpression);
    }

    /// <summary>
    /// クラス宣言 1 件に対して、停止配線 (PSA1001/1002/1003) と無駄な基底継承 (PSA1005) を検査する。
    /// </summary>
    private static void AnalyzeClassDeclaration(
        SyntaxNodeAnalysisContext context)
    {
        var classDeclaration = (ClassDeclarationSyntax)context.Node;

        if (context.SemanticModel.GetDeclaredSymbol(classDeclaration, context.CancellationToken) is not { } typeSymbol)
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

        AnalyzeNoAsyncPhaseOverridden(context, classDeclaration, typeSymbol);

        // PSA1006: [AsyncCmdlet] 型で、あるフェーズの *Async と手書き同期版が両方あり配線が死んでいる。
        AnalyzeAsyncPhaseNotWired(context, classDeclaration, typeSymbol);

        // RunAsyncMethod を型内で呼んでいなければ、この型は PSAsync2 を使っておらず停止配線の検査対象外。
        if (!UsesRunAsyncMethod(context.SemanticModel, classDeclaration, compilation, context.CancellationToken))
        {
            return;
        }

        var stopProcessing = FindStopProcessingOverride(classDeclaration, context.SemanticModel, context.CancellationToken);

        if (isProvider)
        {
            // CmdletProvider には PipelineStopToken が無く、エンジンによる自動吸収も無い。
            // よって StopProcessing の配線はすべての環境で必須になる。
            if (stopProcessing is null &&
                !GeneratesStopProcessing(context.Compilation, typeSymbol, classDeclaration, WellKnownTypeNames.AsyncCmdletProviderAttribute))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.ProviderStopProcessingRequired,
                    classDeclaration.Identifier.GetLocation()));
            }

            return;
        }

        // ここから Cmdlet の検査。基底クラス (AsyncCmdlet / AsyncPSCmdlet) を継承していれば、
        // 停止配線は基底クラスが肩代わりするので何も報告しない。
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
            // 手書き断片には現れなくても配線は生成されるので PSA1001 は出さない (Generator との二重発火を防ぐ)。
            if (GeneratesStopProcessing(context.Compilation, typeSymbol, classDeclaration, WellKnownTypeNames.AsyncCmdletAttribute))
            {
                return;
            }

            // PSA1001: 旧環境で RunAsyncMethod を使うのに StopProcessing の配線が無い。
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.StopProcessingNotWired,
                classDeclaration.Identifier.GetLocation()));

            return;
        }

        // PSA1002: StopProcessing はあるが本体で StopAsyncMethods(this) を呼んでいない。
        if (!CallsStopAsyncMethods(stopProcessing, context.SemanticModel, compilation, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.StopAsyncMethodsNotCalled,
                stopProcessing.Identifier.GetLocation()));
        }
    }

    /// <summary>
    /// PSA1005: <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を直接継承しているのに、非同期メソッドを 1 つもオーバーライドしていない型を報告する。
    /// </summary>
    private static void AnalyzeNoAsyncPhaseOverridden(
        SyntaxNodeAnalysisContext context,
        ClassDeclarationSyntax classDeclaration,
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
            classDeclaration.Identifier.GetLocation()));
    }

    /// <summary>
    /// PSA1006: <c>[AsyncCmdlet]</c> を付けた型で、あるフェーズについて <c>{Phase}Async</c> と手書きの同期 <c>{Phase}()</c> の
    /// 両方が宣言されており (Source Generator は同期側を生成できない)、かつ手書き同期側が
    /// <c>RunAsyncMethod(this.{Phase}Async)</c> を呼んでいないため <c>{Phase}Async</c> が死んでいる型を報告する。
    /// </summary>
    private static void AnalyzeAsyncPhaseNotWired(
        SyntaxNodeAnalysisContext context,
        ClassDeclarationSyntax classDeclaration,
        INamedTypeSymbol typeSymbol)
    {
        // Generator の起動条件と揃える: [AsyncCmdlet] が付いていなければ配線生成が起きず、この診断の前提も成り立たない。
        if (!HasAttribute(context.Compilation, typeSymbol, WellKnownTypeNames.AsyncCmdletAttribute))
        {
            return;
        }

        CheckPhase(context, classDeclaration, WellKnownTypeNames.ProcessRecordAsync, WellKnownTypeNames.ProcessRecord);
        CheckPhase(context, classDeclaration, WellKnownTypeNames.BeginProcessingAsync, WellKnownTypeNames.BeginProcessing);
        CheckPhase(context, classDeclaration, WellKnownTypeNames.EndProcessingAsync, WellKnownTypeNames.EndProcessing);

        static void CheckPhase(
            SyntaxNodeAnalysisContext context,
            ClassDeclarationSyntax classDeclaration,
            string asyncMethodName,
            string syncMethodName)
        {
            var compilation = context.Compilation;
            var semanticModel = context.SemanticModel;
            var cancellationToken = context.CancellationToken;

            // {Phase}Async (CancellationToken を 1 つ受け PSTask を返す) が宣言されていなければ対象外。
            if (!DeclaresAsyncPhase(classDeclaration, asyncMethodName, semanticModel, compilation, cancellationToken))
            {
                return;
            }

            // 手書きの同期 {Phase}() が無ければ Generator が配線を生成するので死なない (対象外)。
            var syncMethod = FindSyncPhaseOverride(classDeclaration, syncMethodName, semanticModel, cancellationToken);
            if (syncMethod is null)
            {
                return;
            }

            // 手書き同期側が RunAsyncMethod(this.{Phase}Async) を呼んでいれば正しく配線されている (対象外)。
            if (CallsRunAsyncMethodWith(syncMethod, asyncMethodName, semanticModel, compilation, cancellationToken))
            {
                return;
            }

            // ここまで来たら {Phase}Async は死んでいる。手書き同期側の識別子位置に報告する。
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.AsyncPhaseNotWired,
                syncMethod.Identifier.GetLocation(),
                asyncMethodName,
                syncMethodName));
        }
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
    /// <paramref name="classDeclaration"/> の中に <c>RunAsyncMethod</c> の呼び出しが 1 つでもあるかを判定する。
    /// </summary>
    /// <remarks>
    /// 糖衣拡張メソッド (<c>CmdletExtensions</c>) と静的メソッド (<c>AsyncMethodRunner</c>) のどちらの経路でも拾えるよう、
    /// 呼び出し先メソッドの名前が <c>RunAsyncMethod</c> で、宣言型が <c>AsyncMethodRunner</c> / <c>CmdletExtensions</c> の
    /// いずれかであることをシンボルで確認する。属性 (<c>[AsyncCmdlet]</c>) の有無には依存しない (目標 6 の直呼びも拾う)。
    /// </remarks>
    private static bool UsesRunAsyncMethod(
        SemanticModel semanticModel,
        ClassDeclarationSyntax classDeclaration,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        foreach (var invocation in classDeclaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (IsRunAsyncMethodCall(invocation, semanticModel, compilation, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="invocation"/> が PSAsync2 の <c>RunAsyncMethod</c> (静的または糖衣拡張) の呼び出しかを判定する。
    /// </summary>
    private static bool IsRunAsyncMethodCall(
        InvocationExpressionSyntax invocation,
        SemanticModel semanticModel,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { Name: WellKnownTypeNames.RunAsyncMethod } method)
        {
            return false;
        }

        // 拡張メソッドとして呼ばれている場合、ContainingType は拡張を宣言する CmdletExtensions になる。
        var declaringType = (method.ReducedFrom ?? method).ContainingType;

        return CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.AsyncMethodRunner, declaringType)
            || CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.CmdletExtensions, declaringType);
    }

    /// <summary>
    /// この型に対して Source Generator が <c>StopProcessing</c> 配線を生成するかを、Generator の起動条件を
    /// 再現して判定する。生成される場合、その配線は手書き断片には現れず別ファイル (*.g.cs) に出るため、
    /// 停止配線の欠落診断 (PSA1001 / PSA1003) を出すと Generator と二重発火してしまう。それを抑制する用途に使う。
    /// </summary>
    /// <remarks>
    /// Generator (<see cref="AsyncCmdletGenerator"/>) が <c>StopProcessing</c> を生成する条件は「マーカー属性付き
    /// ∧ <c>partial</c> ∧ 手書き <c>StopProcessing</c> オーバーライド無し」。手書きがある場合は Generator も生成を
    /// スキップし、その手書きは PSA1002 (<c>StopAsyncMethods</c> 未呼び出し) の通常検査に乗るので、ここでは
    /// <c>stopProcessing is null</c> の呼び出し側と合わせて「手書きが無い」ケースだけを抑制対象にする。
    /// </remarks>
    private static bool GeneratesStopProcessing(
        Compilation compilation,
        INamedTypeSymbol typeSymbol,
        ClassDeclarationSyntax classDeclaration,
        string attributeMetadataName)
    {
        return classDeclaration.Modifiers.Any(SyntaxKind.PartialKeyword)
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
        foreach (var attribute in typeSymbol.GetAttributes())
        {
            if (CmdletSymbols.MatchesAnyWellKnownType(compilation, attributeMetadataName, attribute.AttributeClass))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// このクラス宣言が <paramref name="asyncMethodName"/> という名前の、<c>CancellationToken</c> を 1 つ受け取り
    /// <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返すメソッドを宣言しているかを判定する。
    /// </summary>
    private static bool DeclaresAsyncPhase(
        ClassDeclarationSyntax classDeclaration,
        string asyncMethodName,
        SemanticModel semanticModel,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        foreach (var method in classDeclaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (method.Identifier.ValueText != asyncMethodName)
            {
                continue;
            }

            if (semanticModel.GetDeclaredSymbol(method, cancellationToken) is { Parameters.Length: 1 } methodSymbol &&
                methodSymbol.Parameters[0].Type is INamedTypeSymbol { Name: "CancellationToken" } &&
                CmdletSymbols.IsPSTaskType(methodSymbol.ReturnType, compilation))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// このクラス宣言が <paramref name="syncMethodName"/> という名前の (引数無しの) 同期フェーズをオーバーライドしていれば、
    /// その宣言構文を返す。無ければ <c>null</c>。
    /// </summary>
    private static MethodDeclarationSyntax? FindSyncPhaseOverride(
        ClassDeclarationSyntax classDeclaration,
        string syncMethodName,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        foreach (var method in classDeclaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (method.Identifier.ValueText != syncMethodName)
            {
                continue;
            }

            if (semanticModel.GetDeclaredSymbol(method, cancellationToken) is { IsOverride: true, Parameters.IsEmpty: true })
            {
                return method;
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="method"/> の本体で <c>RunAsyncMethod(this.{asyncMethodName})</c> (静的または糖衣拡張) を
    /// 呼んでいるかを判定する。引数として渡されているメソッドグループが対象の <paramref name="asyncMethodName"/> を
    /// 指していることまで確認する。
    /// </summary>
    private static bool CallsRunAsyncMethodWith(
        MethodDeclarationSyntax method,
        string asyncMethodName,
        SemanticModel semanticModel,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!IsRunAsyncMethodCall(invocation, semanticModel, compilation, cancellationToken))
            {
                continue;
            }

            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                if (ReferencesMethod(argument.Expression, asyncMethodName, semanticModel, cancellationToken))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="expression"/> が <paramref name="asyncMethodName"/> という名前のメソッド (メソッドグループ) を
    /// 指しているかを判定する。<c>this.ProcessRecordAsync</c> のようなメソッドグループ参照、および
    /// <c>ct =&gt; this.ProcessRecordAsync(ct)</c> のようなラムダの両方を、シンボル解決で拾う。
    /// </summary>
    private static bool ReferencesMethod(
        ExpressionSyntax expression,
        string asyncMethodName,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        // メソッドグループ (this.ProcessRecordAsync) は GetSymbolInfo が候補を返す。
        var symbolInfo = semanticModel.GetSymbolInfo(expression, cancellationToken);

        foreach (var candidate in Candidates(symbolInfo))
        {
            if (candidate is IMethodSymbol { Name: var name } && name == asyncMethodName)
            {
                return true;
            }
        }

        // ラムダ (ct => this.ProcessRecordAsync(ct)) の場合は本体の呼び出しを辿る。
        foreach (var invocation in expression.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol { Name: var name } &&
                name == asyncMethodName)
            {
                return true;
            }
        }

        return false;

        static System.Collections.Generic.IEnumerable<ISymbol> Candidates(SymbolInfo symbolInfo)
        {
            if (symbolInfo.Symbol is not null)
            {
                yield return symbolInfo.Symbol;
            }

            foreach (var candidate in symbolInfo.CandidateSymbols)
            {
                yield return candidate;
            }
        }
    }

    /// <summary>
    /// この型が <c>StopProcessing</c> をオーバーライドしていれば、その宣言構文を返す。無ければ <c>null</c>。
    /// </summary>
    private static MethodDeclarationSyntax? FindStopProcessingOverride(
        ClassDeclarationSyntax classDeclaration,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        foreach (var method in classDeclaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (method.Identifier.ValueText != WellKnownTypeNames.StopProcessing)
            {
                continue;
            }

            if (semanticModel.GetDeclaredSymbol(method, cancellationToken) is { IsOverride: true })
            {
                return method;
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="stopProcessing"/> の本体で <c>StopAsyncMethods(this)</c> (静的または糖衣拡張) を呼んでいるかを判定する。
    /// </summary>
    private static bool CallsStopAsyncMethods(
        MethodDeclarationSyntax stopProcessing,
        SemanticModel semanticModel,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        foreach (var invocation in stopProcessing.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { Name: WellKnownTypeNames.StopAsyncMethods } method)
            {
                continue;
            }

            var declaringType = (method.ReducedFrom ?? method).ContainingType;

            if (CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.AsyncMethodRunner, declaringType) ||
                CmdletSymbols.MatchesAnyWellKnownType(compilation, WellKnownTypeNames.CmdletExtensions, declaringType))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// この型が <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を継承しているかを判定する。継承していれば停止配線は基底が肩代わりする。
    /// </summary>
    private static bool InheritsAsyncBaseClass(
        INamedTypeSymbol typeSymbol,
        Compilation compilation)
    {
        return CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.AsyncCmdlet, typeSymbol)
            || CmdletSymbols.InheritsFromOrEquals(compilation, WellKnownTypeNames.AsyncPSCmdlet, typeSymbol);
    }
}
