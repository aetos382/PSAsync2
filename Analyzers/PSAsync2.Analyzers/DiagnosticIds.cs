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
}
