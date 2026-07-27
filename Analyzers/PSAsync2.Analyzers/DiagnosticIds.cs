namespace PSAsync2.Analyzers;

/// <summary>
/// PSAsync2 の Roslyn コンポーネントが報告する診断の ID を定義する。
/// </summary>
/// <remarks>
/// 診断の詳細は設計文書 §9.4 を参照。個々の診断は実装時に順次追加する。
/// </remarks>
internal static class DiagnosticIds
{
    /// <summary>診断 ID の共通プレフィックス。</summary>
    public const string Prefix = "PSA";

    /// <summary>
    /// <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返す async 関数内の await に対する <c>CA2007</c>
    /// (<c>ConfigureAwait</c> を付けろ) を抑制する <see cref="Microsoft.CodeAnalysis.SuppressionDescriptor"/> の ID。
    /// </summary>
    public const string SuppressConfigureAwait = Prefix + "SPR001";

    /// <summary>
    /// <c>Cmdlet</c> の同期メンバ呼び出しに対する <c>CA1849</c>
    /// (async 内で同期 API を呼ぶな) を抑制する <see cref="Microsoft.CodeAnalysis.SuppressionDescriptor"/> の ID。
    /// </summary>
    public const string SuppressSyncOutput = Prefix + "SPR002";

    /// <summary>
    /// 旧環境 (<c>PipelineStopToken</c> を持たない) で <c>RunAsyncMethod(this, …)</c> を使う <c>Cmdlet</c> が
    /// <c>StopProcessing</c> のオーバーライドも基底クラス継承もしておらず、パイプライン停止に応答できないことを報告する診断の ID。
    /// </summary>
    public const string StopProcessingNotWired = Prefix + "1001";

    /// <summary>
    /// 旧環境で <c>Cmdlet</c> が <c>StopProcessing</c> をオーバーライドしているものの、その本体で
    /// <c>StopAsyncMethods(this)</c> を呼んでおらず、停止が非同期メソッドへ波及しないことを報告する診断の ID。
    /// </summary>
    public const string StopAsyncMethodsNotCalled = Prefix + "1002";

    /// <summary>
    /// <c>RunAsyncMethod(this, …)</c> を使う <c>CmdletProvider</c> が <c>StopProcessing</c> をオーバーライドしていないことを
    /// 報告する診断の ID。<c>CmdletProvider</c> には <c>PipelineStopToken</c> が無いため、このオーバーライドはすべての環境で必須となる。
    /// </summary>
    public const string ProviderStopProcessingRequired = Prefix + "1003";

    /// <summary>
    /// <c>PSTask</c> / <c>PSTask&lt;T&gt;</c> を返す async 関数内の await に、no-op となる <c>ConfigureAwait</c> を付けていることを報告する診断の ID。
    /// 継続はビルダーがメインスレッドへ戻すため、継続先を指定する <c>ConfigureAwait(bool)</c> や
    /// <c>ConfigureAwaitOptions.None</c> / <c>ContinueOnCapturedContext</c> は無効 (no-op) で、付けても害はないが冗長である。
    /// 対して <c>SuppressThrowing</c> / <c>ForceYielding</c> は awaiter 自体の挙動を変え効果があるため対象外。
    /// </summary>
    public const string RedundantConfigureAwait = Prefix + "1004";

    /// <summary>
    /// <c>AsyncCmdlet</c> / <c>AsyncPSCmdlet</c> を継承しているのに <c>*Async</c> メソッドを 1 つもオーバーライドしておらず、
    /// 基底クラスの継承が無意味になっていることを報告する診断の ID。
    /// </summary>
    public const string NoAsyncPhaseOverridden = Prefix + "1005";

    /// <summary>
    /// <c>[AsyncCmdlet]</c> を付けた型が、あるフェーズについて <c>{Phase}Async</c> と手書きの同期 <c>{Phase}()</c> の
    /// 両方を宣言しており (Source Generator は同期側を生成できない)、かつ手書きの同期側が
    /// <c>RunAsyncMethod(this.{Phase}Async)</c> を呼んでいないため、<c>{Phase}Async</c> がどこからも呼ばれず
    /// 死んでいることを報告する診断の ID。手書き同期側が自分で非同期メソッドを呼び出していれば報告しない。
    /// </summary>
    public const string AsyncPhaseNotWired = Prefix + "1006";

    /// <summary>
    /// マーカー属性 (<c>[AsyncCmdlet]</c> / <c>[AsyncCmdletProvider]</c>) を付けた型、またはそれを包む外側の型が
    /// <c>partial</c> でないため Source Generator が同期側のオーバーライドを生成できないことを報告する診断の ID。
    /// <c>partial</c> を欠く宣言ごとに 1 件報告する。
    /// </summary>
    public const string MissingPartialModifier = Prefix + "1007";

    /// <summary>
    /// マーカー属性を付けた型、またはそれを包む外側の型がジェネリックであるため Source Generator が
    /// 同期側のオーバーライドを生成しないことを報告する診断の ID。開いたジェネリック型はインスタンス化できず cmdlet /
    /// プロバイダーになれないため、生成しても無意味である。
    /// </summary>
    public const string GenericCmdletType = Prefix + "1008";

    /// <summary>
    /// <c>[AsyncCmdlet]</c> を付けた型に <c>{Phase}Async</c> という名前のメソッドがあるが、Source Generator が
    /// 認識するシグネチャ (<c>CancellationToken</c> を 1 つ受け <c>PSTask</c> を返す) のオーバーロードが 1 つも無く、
    /// そのフェーズには何も生成されないことを報告する診断の ID。
    /// </summary>
    public const string InvalidAsyncPhaseSignature = Prefix + "1009";

    /// <summary>
    /// <c>[AsyncCmdlet]</c> が付いているのに、Source Generator が認識する <c>{Phase}Async</c> の宣言が 1 つも無く、
    /// 属性が何も生成していないことを報告する診断の ID。
    /// </summary>
    public const string NoValidAsyncPhaseDeclared = Prefix + "1010";

    /// <summary>
    /// マーカー属性が対応する基底型 (<c>Cmdlet</c> / <c>CmdletProvider</c>) を継承していない型に付いており、
    /// Source Generator がそのフェーズに何も生成しないことを報告する診断の ID。
    /// </summary>
    public const string MarkerAttributeOnNonCmdletType = Prefix + "1011";

    /// <summary>
    /// <c>[AsyncCmdlet]</c> を付けた型で、あるフェーズについて <c>{Phase}Async</c> という名前のメソッドも
    /// 手書きの同期 <c>{Phase}()</c> も無い (= そのフェーズを非同期化していない) ことを報告する診断の ID。
    /// </summary>
    /// <remarks>
    /// そのフェーズが不要なだけである場合が大半なので既定の重大度は <c>Hidden</c> (silent) にし、利用者には
    /// 見せない。目的は雛形を追加する CodeFix を IDE の電球に出すことにある (Silent の規則に登録された CodeFix は
    /// 診断が不可視でも提示される)。「全フェーズを書く」規約のチームは <c>.editorconfig</c> で昇格できる。
    /// </remarks>
    public const string AsyncPhaseNotDeclared = Prefix + "1012";
}
