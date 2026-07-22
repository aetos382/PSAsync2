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
}
