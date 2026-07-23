namespace PSAsync2.Analyzers;

/// <summary>
/// PSAsync2 の Roslyn コンポーネントがメタデータ名で解決する型の名前を集約する。
/// </summary>
internal static class WellKnownTypeNames
{
    /// <summary>非ジェネリックの <c>PSAsync2.PSTask</c>。</summary>
    public const string PSTask = "PSAsync2.PSTask";

    /// <summary>ジェネリックの <c>PSAsync2.PSTask&lt;T&gt;</c>。</summary>
    public const string PSTaskOfT = "PSAsync2.PSTask`1";

    /// <summary><c>System.Management.Automation.Cmdlet</c>。</summary>
    public const string Cmdlet = "System.Management.Automation.Cmdlet";
}
