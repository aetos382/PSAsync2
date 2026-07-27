using Microsoft.CodeAnalysis;

namespace PSAsync2.Analyzers;

/// <summary>
/// <see cref="AsyncCmdletAnalyzer"/> が報告する診断の <see cref="DiagnosticDescriptor"/> を集約する。
/// </summary>
/// <remarks>
/// 文言 (タイトル・メッセージ・説明) は <c>Messages.resx</c> (英語) / <c>Messages.ja.resx</c> (日本語) で管理し、
/// <see cref="LocalizableResourceString"/> 経由で解決する。診断の意図は設計文書 §9.4 を参照。
/// </remarks>
internal static class DiagnosticDescriptors
{
    /// <summary>停止応答の欠落など、信頼性に関わる診断のカテゴリ。</summary>
    private const string ReliabilityCategory = "Reliability";

    /// <summary>冗長・無意味なコードなど、書き方に関わる診断のカテゴリ。</summary>
    private const string UsageCategory = "Usage";

    /// <summary>
    /// PSA1001: 旧環境で <c>RunAsyncMethod(this, …)</c> を使う <c>Cmdlet</c> が <c>StopProcessing</c> をオーバーライドしていない。
    /// </summary>
    public static readonly DiagnosticDescriptor StopProcessingNotWired = Create(
        DiagnosticIds.StopProcessingNotWired,
        nameof(Messages.PSA1001Title),
        nameof(Messages.PSA1001Message),
        nameof(Messages.PSA1001Description),
        ReliabilityCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1002: <c>StopProcessing</c> をオーバーライドしているが本体で <c>StopAsyncMethods(this)</c> を呼んでいない。
    /// </summary>
    public static readonly DiagnosticDescriptor StopAsyncMethodsNotCalled = Create(
        DiagnosticIds.StopAsyncMethodsNotCalled,
        nameof(Messages.PSA1002Title),
        nameof(Messages.PSA1002Message),
        nameof(Messages.PSA1002Description),
        ReliabilityCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1003: <c>RunAsyncMethod(this, …)</c> を使う <c>CmdletProvider</c> が <c>StopProcessing</c> をオーバーライドしていない。
    /// </summary>
    public static readonly DiagnosticDescriptor ProviderStopProcessingRequired = Create(
        DiagnosticIds.ProviderStopProcessingRequired,
        nameof(Messages.PSA1003Title),
        nameof(Messages.PSA1003Message),
        nameof(Messages.PSA1003Description),
        ReliabilityCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1004: <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返す async 関数内の await に冗長な <c>ConfigureAwait</c> を付けている。
    /// </summary>
    public static readonly DiagnosticDescriptor RedundantConfigureAwait = Create(
        DiagnosticIds.RedundantConfigureAwait,
        nameof(Messages.PSA1004Title),
        nameof(Messages.PSA1004Message),
        nameof(Messages.PSA1004Description),
        UsageCategory,
        DiagnosticSeverity.Info);

    /// <summary>
    /// PSA1005: <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を継承しているのに <c>*Async</c> メソッドを 1 つもオーバーライドしていない。
    /// </summary>
    public static readonly DiagnosticDescriptor NoAsyncPhaseOverridden = Create(
        DiagnosticIds.NoAsyncPhaseOverridden,
        nameof(Messages.PSA1005Title),
        nameof(Messages.PSA1005Message),
        nameof(Messages.PSA1005Description),
        UsageCategory,
        DiagnosticSeverity.Info);

    /// <summary>
    /// PSA1006: <c>[AsyncCmdlet]</c> の型で <c>{Phase}Async</c> と手書き同期 <c>{Phase}()</c> の両方があり、
    /// 手書き同期側が <c>RunAsyncMethod(this.{Phase}Async)</c> を呼んでいないため <c>{Phase}Async</c> が死んでいる。
    /// </summary>
    public static readonly DiagnosticDescriptor AsyncPhaseNotWired = Create(
        DiagnosticIds.AsyncPhaseNotWired,
        nameof(Messages.PSA1006Title),
        nameof(Messages.PSA1006Message),
        nameof(Messages.PSA1006Description),
        ReliabilityCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1007: マーカー属性を付けた型 (または入れ子の外側の型) が <c>partial</c> でないため同期側のオーバーライドが生成されない。
    /// </summary>
    public static readonly DiagnosticDescriptor MissingPartialModifier = Create(
        DiagnosticIds.MissingPartialModifier,
        nameof(Messages.PSA1007Title),
        nameof(Messages.PSA1007Message),
        nameof(Messages.PSA1007Description),
        ReliabilityCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1008: マーカー属性を付けた型 (または入れ子の外側の型) がジェネリックであるため同期側のオーバーライドが生成されない。
    /// </summary>
    public static readonly DiagnosticDescriptor GenericCmdletType = Create(
        DiagnosticIds.GenericCmdletType,
        nameof(Messages.PSA1008Title),
        nameof(Messages.PSA1008Message),
        nameof(Messages.PSA1008Description),
        ReliabilityCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1009: <c>{Phase}Async</c> という名前のメソッドはあるが、認識されるシグネチャのオーバーロードが無い。
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidAsyncPhaseSignature = Create(
        DiagnosticIds.InvalidAsyncPhaseSignature,
        nameof(Messages.PSA1009Title),
        nameof(Messages.PSA1009Message),
        nameof(Messages.PSA1009Description),
        ReliabilityCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1010: <c>[AsyncCmdlet]</c> が付いているのに、認識される <c>{Phase}Async</c> の宣言が 1 つも無い。
    /// </summary>
    public static readonly DiagnosticDescriptor NoValidAsyncPhaseDeclared = Create(
        DiagnosticIds.NoValidAsyncPhaseDeclared,
        nameof(Messages.PSA1010Title),
        nameof(Messages.PSA1010Message),
        nameof(Messages.PSA1010Description),
        UsageCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1011: マーカー属性が対応する基底型 (<c>Cmdlet</c> / <c>CmdletProvider</c>) を継承しない型に付いている。
    /// </summary>
    public static readonly DiagnosticDescriptor MarkerAttributeOnNonCmdletType = Create(
        DiagnosticIds.MarkerAttributeOnNonCmdletType,
        nameof(Messages.PSA1011Title),
        nameof(Messages.PSA1011Message),
        nameof(Messages.PSA1011Description),
        UsageCategory,
        DiagnosticSeverity.Warning);

    /// <summary>
    /// PSA1012: <c>[AsyncCmdlet]</c> 型で、あるフェーズを非同期化していない。
    /// </summary>
    /// <remarks>
    /// 既定では <see cref="DiagnosticSeverity.Hidden"/> (= <c>.editorconfig</c> の <c>silent</c>) にする。
    /// フェーズを非同期化しないのは大抵ただの設計判断なので警告として見せればほぼ全部がノイズになるが、
    /// 雛形を追加する CodeFix は有用である。Silent の規則に登録された CodeFix は診断が利用者に見えなくても
    /// IDE の電球に提示されるため、この重大度で「見せずに Fix だけ出す」が成立する
    /// (<c>None</c> にすると提示されない)。規約として要求したいチームは <c>.editorconfig</c> で昇格できる。
    /// </remarks>
    public static readonly DiagnosticDescriptor AsyncPhaseNotDeclared = Create(
        DiagnosticIds.AsyncPhaseNotDeclared,
        nameof(Messages.PSA1012Title),
        nameof(Messages.PSA1012Message),
        nameof(Messages.PSA1012Description),
        UsageCategory,
        DiagnosticSeverity.Hidden);

    /// <summary>
    /// リソースからタイトル・メッセージ・説明を引いて <see cref="DiagnosticDescriptor"/> を生成する。
    /// </summary>
    private static DiagnosticDescriptor Create(
        string id,
        string titleResourceName,
        string messageResourceName,
        string descriptionResourceName,
        string category,
        DiagnosticSeverity defaultSeverity)
    {
        return new DiagnosticDescriptor(
            id: id,
            title: GetResourceString(titleResourceName),
            messageFormat: GetResourceString(messageResourceName),
            category: category,
            defaultSeverity: defaultSeverity,
            isEnabledByDefault: true,
            description: GetResourceString(descriptionResourceName));
    }

    /// <summary>
    /// <paramref name="resourceName"/> のリソースを引く <see cref="LocalizableResourceString"/> を生成する。
    /// </summary>
    private static LocalizableResourceString GetResourceString(
        string resourceName)
    {
        return new LocalizableResourceString(resourceName, Messages.ResourceManager, typeof(Messages));
    }
}
